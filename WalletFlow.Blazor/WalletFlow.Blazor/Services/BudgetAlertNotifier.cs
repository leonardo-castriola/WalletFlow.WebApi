using Microsoft.AspNetCore.SignalR;
using Microsoft.JSInterop;
using WalletFlow.Application.DTOs;
using WalletFlow.Blazor.Components.Layout;

namespace WalletFlow.Blazor.Services;

public sealed class BudgetAlertNotifier(
    IHubContext<BudgetAlertsHub> alertHub,
    IJSRuntime jsRuntime,
    ILogger<BudgetAlertNotifier> logger)
{
    public async Task NotifyTransactionsUpdatedAsync(string userId, CancellationToken cancellationToken = default)
    {
        try
        {
            await alertHub.Clients.Group(BudgetAlertsHub.GroupName(userId))
                .SendAsync("TransacoesAtualizadas", cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao publicar a atualização de movimentações; a operação financeira foi concluída.");
        }
    }

    public async Task NotifyBudgetAlertAsync(
        string userId,
        AlertaOrcamentoDto alert,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await alertHub.Clients.Group(BudgetAlertsHub.GroupName(userId))
                .SendAsync("AlertaOrcamento", alert, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao publicar o alerta de orçamento no SignalR; a operação financeira foi concluída.");
        }

        try
        {
            await jsRuntime.InvokeVoidAsync("walletFlowShowBudgetAlert", cancellationToken, alert);
        }
        catch (Exception)
        {
            // Se o circuito interativo não estiver ativo, a entrega ocorre via SignalR Hub.
        }
    }
}
