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

    [Fact]
    public async Task PaginasAutenticadasSaoResponsivasNoMobileSemEstouroHorizontal()
    {
        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 360, Height = 800 }
        });
        var page = await context.NewPageAsync();

        var email = $"mobile-{Guid.NewGuid():N}@walletflow.test";
        const string password = "WalletFlow#Mob2026!";
        const string longUnbrokenDescription = "PIX_TRANSF_00012345678901234567890_CONTA_ENERGIA_SEM_ESPACOS";

        // 1. Cadastro e login em viewport mobile 360x800
        await page.GotoAsync($"{fixture.BaseAddress}criar-conta", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await AssertNoHorizontalOverflowAsync(page, "criar-conta");

        await page.FillAsync("#register-name", "Usuário Mobile WalletFlow");
        await page.SelectOptionAsync("#register-gender", "Neutro");
        await page.FillAsync("#register-email", email);
        await page.FillAsync("#register-phone", "(21) 98888-7777");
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

        await page.GotoAsync(fixture.BaseAddress, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("[data-system-status-badge][data-state='ready']").WaitForAsync(new() { Timeout = 15000 });
        await AssertNoHorizontalOverflowAsync(page, "login");

        await page.FillAsync("#login-email", email);
        await page.FillAsync("#login-password", password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Entrar" }).ClickAsync();
        await page.WaitForURLAsync(url => url.Contains("/inicio", StringComparison.OrdinalIgnoreCase), new() { Timeout = 15000 });

        // 2. Criar uma receita e uma despesa com descrição longa sem espaços (teste de quebra de célula)
        await page.GotoAsync($"{fixture.BaseAddress}transacoes/nova", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.FillAsync("#descricao", "Salário Mobile");
        await page.FillAsync("#valor", "3000");
        await page.SelectOptionAsync("#tipo", "Receita");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar transação" }).ClickAsync();
        await page.Locator(".success-message").WaitForAsync(new() { Timeout = 15000 });
        await page.Locator(".success-message .btn-close").ClickAsync();

        await page.FillAsync("#descricao", longUnbrokenDescription);
        await page.FillAsync("#valor", "125.50");
        await page.SelectOptionAsync("#tipo", "Despesa");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar transação" }).ClickAsync();
        await page.Locator(".success-message").WaitForAsync(new() { Timeout = 15000 });

        // 3. Auditar todas as rotas autenticadas em 360x800
        string[] authenticatedRoutes =
        [
            "inicio",
            "painel",
            "transacoes",
            "transacoes/nova",
            "transacoes/importar",
            "orcamento",
            "meu-cadastro"
        ];

        foreach (var route in authenticatedRoutes)
        {
            await page.GotoAsync($"{fixture.BaseAddress}{route}", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            await page.Locator(".top-row [data-system-status-badge][data-state='ready']").WaitForAsync(new() { Timeout = 15000 });

            await AssertNoHorizontalOverflowAsync(page, route);
            await AssertMobileTopbarFitsAsync(page, route);

            if (route == "transacoes")
            {
                await page.GetByText(longUnbrokenDescription).WaitForAsync(new() { Timeout = 15000 });
                var descOverflow = await page.EvaluateAsync<string>(@"() => {
                    const cell = document.querySelector('.transaction-description');
                    const wrapper = document.querySelector('.table-responsive');
                    if (!cell || !wrapper) return 'missing';
                    const cellRect = cell.getBoundingClientRect();
                    const wrapperRect = wrapper.getBoundingClientRect();
                    if (wrapperRect.right > window.innerWidth + 1) {
                        return `wrapper.right=${wrapperRect.right.toFixed(1)} > innerWidth=${window.innerWidth}`;
                    }
                    return `ok:cellWidth=${cellRect.width.toFixed(1)}`;
                }");
                Assert.StartsWith("ok:", descOverflow);
            }
            else if (route == "painel")
            {
                var focusableChartGroups = page.Locator("g.chart-hover-group[tabindex='0']");
                await focusableChartGroups.First.WaitForAsync(new() { Timeout = 15000 });
                Assert.True(await focusableChartGroups.CountAsync() >= 1);
                await focusableChartGroups.First.FocusAsync();
            }
        }
    }

    private static async Task AssertNoHorizontalOverflowAsync(IPage page, string route)
    {
        var diagnostics = await page.EvaluateAsync<string>(@"() => {
            const scrollWidth = document.documentElement.scrollWidth;
            const innerWidth = window.innerWidth;
            if (scrollWidth <= innerWidth + 1) return 'ok';
            const offenders = [];
            for (const el of document.querySelectorAll('*')) {
                const rect = el.getBoundingClientRect();
                if (rect.width > 0 && rect.right > innerWidth + 1) {
                    const cls = typeof el.className === 'string' ? el.className.trim() : '';
                    offenders.push(`${el.tagName.toLowerCase()}${cls ? '.' + cls.split(/\s+/).join('.') : ''}(right=${rect.right.toFixed(1)},w=${rect.width.toFixed(1)})`);
                    if (offenders.length >= 6) break;
                }
            }
            return `scrollWidth=${scrollWidth} > innerWidth=${innerWidth}; offenders=[${offenders.join(', ')}]`;
        }");

        Assert.True(diagnostics == "ok", $"Estouro horizontal em '{route}' (360x800): {diagnostics}");
    }

    private static async Task AssertMobileTopbarFitsAsync(IPage page, string route)
    {
        var topbarReport = await page.EvaluateAsync<string>(@"() => {
            const topRow = document.querySelector('.top-row');
            const title = document.querySelector('.topbar-title');
            const actions = document.querySelector('.topbar-actions');
            const subtitle = document.querySelector('.topbar-subtitle');
            if (!topRow || !title || !actions) return 'missing topbar elements';
            const innerWidth = window.innerWidth;
            const titleRect = title.getBoundingClientRect();
            const actionsRect = actions.getBoundingClientRect();
            const subtitleVisible = subtitle && getComputedStyle(subtitle).display !== 'none';
            if (subtitleVisible) return 'subtitle should be hidden on 360px mobile';
            if (titleRect.right > actionsRect.left + 1) {
                return `title.right=${titleRect.right.toFixed(1)} overlaps actions.left=${actionsRect.left.toFixed(1)}`;
            }
            if (actionsRect.right > innerWidth + 1) {
                return `actions.right=${actionsRect.right.toFixed(1)} > innerWidth=${innerWidth}`;
            }
            return 'ok';
        }");

        Assert.True(topbarReport == "ok", $"Topbar inválida em '{route}' (360x800): {topbarReport}");
    }
}
