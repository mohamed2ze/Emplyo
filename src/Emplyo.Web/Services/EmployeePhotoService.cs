using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Employees;
using Emplyo.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace Emplyo.Web.Services;

public sealed record EmployeePhoto(Stream Content, string ContentType);

/// <summary>
/// Owns employee profile-photo storage concerns: validation, saving, cleanup of
/// replaced uploads, and resolving both private uploads and embedded demo photos
/// for the authorized photo endpoint.
/// </summary>
public sealed class EmployeePhotoService
{
    private const string SeededPhotoPrefix = "img/employees/";
    private const string EmbeddedPhotoPrefix = "Emplyo.Web.Resources.EmployeePhotos.";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> SeededPhotoResources = new(() =>
    {
        var assembly = typeof(EmployeePhotoService).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(EmbeddedPhotoPrefix, StringComparison.Ordinal))
            .ToDictionary(
                name => name[EmbeddedPhotoPrefix.Length..],
                name => name,
                StringComparer.OrdinalIgnoreCase);
    });

    private readonly IFileStorageService _storage;
    private readonly IEmployeeService _employees;
    private readonly ILogger<EmployeePhotoService> _logger;

    public EmployeePhotoService(
        IFileStorageService storage,
        IEmployeeService employees,
        ILogger<EmployeePhotoService> logger)
    {
        _storage = storage;
        _employees = employees;
        _logger = logger;
    }

    public EmployeePhoto? Open(string? photoPath)
    {
        if (string.IsNullOrWhiteSpace(photoPath)) return null;

        if (photoPath.StartsWith(SeededPhotoPrefix, StringComparison.Ordinal))
        {
            if (!TryGetSeededResource(photoPath, out var resourceName)) return null;
            var seededStream = typeof(EmployeePhotoService).Assembly.GetManifestResourceStream(resourceName);
            return seededStream is null
                ? null
                : new EmployeePhoto(seededStream, ImageUploads.ContentTypeFor(photoPath));
        }

        if (!_storage.Exists(photoPath)) return null;
        return new EmployeePhoto(_storage.OpenRead(photoPath), ImageUploads.ContentTypeFor(photoPath));
    }

    /// <summary>
    /// Validates and saves a replacement photo, then removes the previously uploaded
    /// file. Returns a user-facing validation error, or null on success.
    /// </summary>
    public async Task<string?> UploadAsync(int employeeId, IFormFile? photo, CancellationToken ct = default)
    {
        var validationError = await ImageUploads.ValidateAsync(photo, ct);
        if (validationError is not null) return validationError;

        var existing = await _employees.GetByIdAsync(employeeId, ct)
            ?? throw new NotFoundException("Employee not found.");
        var previousPath = existing.ProfilePhotoPath;

        string stored;
        await using (var stream = photo!.OpenReadStream())
        {
            stored = await _storage.SaveAsync(stream, photo.FileName, ct);
        }

        try
        {
            await _employees.UpdatePhotoAsync(employeeId, stored, ct);
        }
        catch
        {
            TryDelete(stored, "newly saved");
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousPath)
            && !string.Equals(previousPath, stored, StringComparison.Ordinal)
            && !IsSeededPhoto(previousPath))
        {
            TryDelete(previousPath, "replaced");
        }

        return null;
    }

    public static bool IsSeededPhoto(string? photoPath)
        => !string.IsNullOrEmpty(photoPath)
           && photoPath.StartsWith(SeededPhotoPrefix, StringComparison.Ordinal);

    private static bool TryGetSeededResource(string? photoPath, out string resourceName)
    {
        resourceName = string.Empty;
        if (!IsSeededPhoto(photoPath)) return false;

        var fileName = photoPath![SeededPhotoPrefix.Length..];
        if (fileName.Length == 0
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.Contains("..", StringComparison.Ordinal)
            || !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal))
        {
            return false;
        }

        return SeededPhotoResources.Value.TryGetValue(fileName, out resourceName!);
    }

    private void TryDelete(string storedFileName, string reason)
    {
        try
        {
            _storage.Delete(storedFileName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete {Reason} profile photo {StoredFileName}.", reason, storedFileName);
        }
    }
}
