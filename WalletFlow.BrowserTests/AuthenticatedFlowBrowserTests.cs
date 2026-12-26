using Microsoft.Playwright;
using Xunit;

namespace WalletFlow.BrowserTests;

[Collection(WalletFlowBrowserCollection.Name)]
public sealed class AuthenticatedFlowBrowserTests(WalletFlowBrowserFixture fixture)
{
    [Fact]
    public async Task FluxoCompletoCadastroLoginTransacaoPainelEOrcamentoFuncionaPontaAPonta()
    {
        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();

        var email = $"e2e-{Guid.NewGuid():N}@walletflow.test";
        const string password = "WalletFlow#E2E2026!";

        // 1. Cadastro completo
        await page.GotoAsync($"{fixture.BaseAddress}criar-conta", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.FillAsync("#register-name", "Usuário E2E WalletFlow");
        await page.SelectOptionAsync("#register-gender", "Neutro");
        await page.FillAsync("#register-email", email);
        await page.FillAsync("#register-phone", "(21) 99999-8888");
        await page.FillAsync("#register-cpf", "52998224725");
        await page.FillAsync("#register-cep", "20040002");
        await page.FillAsync("#register-state", "RJ");
        await page.FillAsync("#register-street", "Avenida Rio Branco");
        await page.FillAsync("#register-number", "100");
        await page.FillAsync("#register-neighborhood", "Centro");
        await page.FillAsync("#register-city", "Rio de Janeiro");
        await page.FillAsync("#register-password", password);
        await page.FillAsync("#register-confirm-password", password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Cadastrar novo usuário" }).ClickAsync();
        await page.Locator(".identity-notice").WaitForAsync(new() { Timeout = 15000 });

        // 2. Login + validação do badge "Sistema Pronto" no login e no topo autenticado
        await page.GotoAsync(fixture.BaseAddress, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var loginStatusBadge = page.Locator("[data-system-status-badge][data-state='ready']");
        await loginStatusBadge.WaitForAsync(new() { Timeout = 15000 });
        Assert.Contains("Sistema Pronto", await loginStatusBadge.InnerTextAsync());

        await page.FillAsync("#login-email", email);
        await page.FillAsync("#login-password", password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Entrar" }).ClickAsync();
        await page.WaitForURLAsync(url => url.Contains("/inicio", StringComparison.OrdinalIgnoreCase), new() { Timeout = 15000 });

        var topbarStatusBadge = page.Locator(".top-row [data-system-status-badge][data-state='ready']");
        await topbarStatusBadge.WaitForAsync(new() { Timeout = 15000 });
        Assert.Contains("Sistema Pronto", await topbarStatusBadge.InnerTextAsync());

        // 3. Cadastrar nova transação (receita)
        await page.GotoAsync($"{fixture.BaseAddress}transacoes/nova", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.FillAsync("#descricao", "Salário E2E");
        await page.FillAsync("#valor", "2500");
        await page.SelectOptionAsync("#tipo", "Receita");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar transação" }).ClickAsync();
        await page.Locator(".success-message").WaitForAsync(new() { Timeout = 15000 });

        // 4. Conferir extrato
        await page.GotoAsync($"{fixture.BaseAddress}transacoes", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GetByText("Salário E2E").WaitForAsync(new() { Timeout = 15000 });

        // 5. Conferir painel financeiro e saldo consolidado
        await page.GotoAsync($"{fixture.BaseAddress}painel", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GetByText("Salário E2E").WaitForAsync(new() { Timeout = 15000 });
        var balanceText = await page.Locator(".balance-value").InnerTextAsync();
        Assert.Contains("2.500", balanceText);

        // 6. Configurar orçamento mensal
        await page.GotoAsync($"{fixture.BaseAddress}orcamento", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.FillAsync("#budget-limit", "1500");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar limite" }).ClickAsync();
        await page.Locator(".budget-summary").WaitForAsync(new() { Timeout = 15000 });
        var budgetSummaryText = await page.Locator(".budget-summary").InnerTextAsync();
        Assert.Contains("1.500", budgetSummaryText);
    }
}
