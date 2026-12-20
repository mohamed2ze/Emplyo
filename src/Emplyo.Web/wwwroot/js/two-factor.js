(function () {
    "use strict";

    function ready(fn) {
        if (document.readyState !== "loading") fn();
        else document.addEventListener("DOMContentLoaded", fn);
    }

    ready(function () {
        var generateForm = document.querySelector("form[data-authenticator-generate-form], form[action*='GenerateAuthenticatorKey']");
        var generateButton = document.querySelector("[data-authenticator-generate]");
        if (!generateForm || !generateButton) return;

        generateForm.addEventListener("submit", function (e) {
            e.preventDefault();

            var token = generateForm.querySelector("input[name='__RequestVerificationToken']");
            var headers = { "Accept": "application/json" };
            var body = new URLSearchParams();
            if (token) body.set("__RequestVerificationToken", token.value);

            generateButton.disabled = true;
            generateButton.setAttribute("aria-busy", "true");

            fetch(generateForm.action, {
                method: "POST",
                headers: headers,
                body: body
            }).then(function (response) {
                if (!response.ok) throw new Error("key generation failed");
                return response.json();
            }).then(function (data) {
                var panel = document.querySelector("[data-authenticator-key]");
                if (!panel) return;
                panel.hidden = false;
                var secret = panel.querySelector("[data-authenticator-secret]");
                if (secret) secret.textContent = data.secret || "";
                var uri = panel.querySelector("[data-authenticator-uri]");
                if (uri) uri.textContent = data.otpauthUri || "";
            }).catch(function () {
                window.showToast && window.showToast("The authenticator key could not be generated. Try again.", "error");
            }).then(function () {
                generateButton.disabled = false;
                generateButton.removeAttribute("aria-busy");
            });
        });
    });
})();
