document.addEventListener("click", (event) => {
    const demoFill = event.target.closest("[data-demo-fill]");
    if (demoFill) {
        const emailInput = document.getElementById("login-email");
        const passwordInput = document.getElementById("login-password");
        if (emailInput instanceof HTMLInputElement) {
            emailInput.value = demoFill.getAttribute("data-demo-email") ?? "";
            emailInput.dispatchEvent(new Event("input", { bubbles: true }));
        }
        if (passwordInput instanceof HTMLInputElement) {
            passwordInput.value = demoFill.getAttribute("data-demo-password") ?? "";
            passwordInput.dispatchEvent(new Event("input", { bubbles: true }));
        }
        return;
    }

    const toggle = event.target.closest("[data-password-toggle]");
    if (!toggle) return;

    const input = document.getElementById(toggle.getAttribute("aria-controls"));
    if (!(input instanceof HTMLInputElement)) return;

    const showPassword = input.type === "password";
    input.type = showPassword ? "text" : "password";
    toggle.setAttribute("aria-pressed", String(showPassword));
    toggle.setAttribute("aria-label", showPassword ? "Ocultar senha" : "Mostrar senha");
    toggle.querySelector(".password-eye").hidden = showPassword;
    toggle.querySelector(".password-eye-off").hidden = !showPassword;
});
