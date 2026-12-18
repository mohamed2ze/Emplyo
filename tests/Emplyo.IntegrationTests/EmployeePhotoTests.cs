using System.Text;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Employees;
using Emplyo.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Emplyo.IntegrationTests;

[Collection("integration")]
public class EmployeePhotoTests
{
    private static readonly byte[] JpegBytes =
    {
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01
    };

    private readonly EmplyoWebAppFactory _factory;

    public EmployeePhotoTests(EmplyoWebAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabaseAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Replacing_a_profile_photo_deletes_the_previous_uploaded_file()
    {
        var employeeId = await TestData.EmployeeIdByNumberAsync(_factory, "EMP-0003");
        using var scope = _factory.Services.CreateScope();
        var employees = scope.ServiceProvider.GetRequiredService<IEmployeeService>();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
        var photos = scope.ServiceProvider.GetRequiredService<EmployeePhotoService>();
        var originalPhoto = (await employees.GetByIdAsync(employeeId))?.ProfilePhotoPath;
        string? firstStored = null;
        string? secondStored = null;

        try
        {
            Assert.Null(await photos.UploadAsync(employeeId, Jpeg("first.jpg")));
            firstStored = (await employees.GetByIdAsync(employeeId))?.ProfilePhotoPath;
            Assert.NotNull(firstStored);
            Assert.True(storage.Exists(firstStored!));

            Assert.Null(await photos.UploadAsync(employeeId, Jpeg("second.jpg")));
            secondStored = (await employees.GetByIdAsync(employeeId))?.ProfilePhotoPath;
            Assert.NotNull(secondStored);
            Assert.NotEqual(firstStored, secondStored);
            Assert.False(storage.Exists(firstStored!));
            Assert.True(storage.Exists(secondStored!));
        }
        finally
        {
            await employees.UpdatePhotoAsync(employeeId, originalPhoto);
            if (!string.IsNullOrEmpty(firstStored) && storage.Exists(firstStored)) storage.Delete(firstStored);
            if (!string.IsNullOrEmpty(secondStored) && storage.Exists(secondStored)) storage.Delete(secondStored);
        }
    }

    [Fact]
    public async Task Invalid_photo_upload_does_not_change_the_existing_photo()
    {
        var employeeId = await TestData.EmployeeIdByNumberAsync(_factory, "EMP-0004");
        using var scope = _factory.Services.CreateScope();
        var employees = scope.ServiceProvider.GetRequiredService<IEmployeeService>();
        var photos = scope.ServiceProvider.GetRequiredService<EmployeePhotoService>();
        var originalPhoto = (await employees.GetByIdAsync(employeeId))?.ProfilePhotoPath;

        var invalidBytes = Encoding.UTF8.GetBytes("<html>not an image</html>");
        var invalid = new FormFile(
            new MemoryStream(invalidBytes),
            0,
            invalidBytes.Length,
            "photo",
            "photo.jpg");

        var error = await photos.UploadAsync(employeeId, invalid);

        Assert.NotNull(error);
        Assert.Equal(originalPhoto, (await employees.GetByIdAsync(employeeId))?.ProfilePhotoPath);
    }

    private static FormFile Jpeg(string fileName)
        => new(new MemoryStream(JpegBytes), 0, JpegBytes.Length, "photo", fileName);
}
