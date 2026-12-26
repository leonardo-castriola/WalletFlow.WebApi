using System.Globalization;
using WalletFlow.Blazor.DTOs;

namespace WalletFlow.Blazor.Services;

public sealed record DashboardHoverItem(
    string Chave,
    string Nome,
    string ClassePonto,
    string CorIndicador,
    decimal Valor,
    double X,
    double Y,
    string TextoHover);

public sealed record DashboardHoverGroup(
    IReadOnlyList<DashboardHoverItem> Marcadores,
    double CentroY,
    double CardX,
    double CardY,
    double CardWidth,
    double CardHeight,
    string TooltipNativo);

public static class DashboardChartCalculator
{
    public static readonly CultureInfo CulturaPtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] CoresFatia = ["#2563eb", "#eab308", "#10b981", "#9333ea", "#06b6d4", "#f97316"];

    public static string SvgNumero(double valor) => valor.ToString("0.##", CultureInfo.InvariantCulture);

    public static string NomeMes(DateOnly mes) => mes.ToString("MMM", CulturaPtBr).TrimEnd('.');

    public static decimal SaldoDoMes(PontoEvolucaoFinanceiraDto ponto) => ponto.Receitas - ponto.Despesas;

    public static string CorFatia(int indice) => CoresFatia[indice % CoresFatia.Length];

    public static decimal MinimoFluxo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses) =>
        Math.Min(0m, meses.SelectMany(ponto => new[] { ponto.Receitas, ponto.Despesas, SaldoDoMes(ponto) }).DefaultIfEmpty(0m).Min());

    public static decimal MaximoFluxo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses) =>
        Math.Max(0m, meses.SelectMany(ponto => new[] { ponto.Receitas, ponto.Despesas, SaldoDoMes(ponto) }).DefaultIfEmpty(0m).Max());

    public static decimal ValorNoNivelFluxo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, int nivel)
    {
        var minimo = MinimoFluxo(meses);
        var maximo = MaximoFluxo(meses);
        return maximo - (maximo - minimo) * nivel / 4m;
    }

    public static double YFluxo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, decimal valor)
    {
        var minimo = MinimoFluxo(meses);
        var intervalo = MaximoFluxo(meses) - minimo;
        return intervalo == 0 ? 134d : 224d - (double)((valor - minimo) / intervalo) * 180d;
    }

    public static string PontosFluxo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, Func<PontoEvolucaoFinanceiraDto, decimal> seletor) =>
        string.Join(" ", meses.Select((ponto, indice) => $"{92 + indice * 118},{SvgNumero(YFluxo(meses, seletor(ponto)))}"));

    public static string PontosSaldoComparativo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses) =>
        PontosFluxo(meses, SaldoDoMes);

    public static decimal TotalReceitasPeriodo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses) =>
        meses.Sum(ponto => ponto.Receitas);

    public static double PercentualReceita(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, decimal valor)
    {
        var total = TotalReceitasPeriodo(meses);
        return total <= 0 ? 0d : (double)(valor / total) * 100d;
    }

    public static string FatiaReceitasStyle(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses)
    {
        if (meses.Count == 0)
            return string.Empty;

        var acumulado = 0d;
        var faixas = new List<string>(meses.Count);
        for (var indice = 0; indice < meses.Count; indice++)
        {
            var inicio = acumulado;
            acumulado = indice == meses.Count - 1
                ? 100d
                : Math.Min(100d, acumulado + PercentualReceita(meses, meses[indice].Receitas));
            faixas.Add($"{CorFatia(indice)} {SvgNumero(inicio)}% {SvgNumero(acumulado)}%");
        }

        return $"conic-gradient({string.Join(", ", faixas)})";
    }

    public static double AlturaDespesaPercentual(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, decimal valor)
    {
        var maximo = meses.Select(ponto => ponto.Despesas).DefaultIfEmpty(0m).Max();
        return maximo <= 0 ? 0d : (double)(valor / maximo) * 100d;
    }

    public static double YSaldo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, decimal valor)
    {
        if (meses.Count == 0) return 126d;
        var minimo = Math.Min(0m, meses.Min(ponto => ponto.Saldo));
        var maximo = Math.Max(0m, meses.Max(ponto => ponto.Saldo));
        var intervalo = maximo - minimo;
        return intervalo == 0 ? 126d : 224d - (double)((valor - minimo) / intervalo) * 180d;
    }

    public static decimal SaldoNoNivel(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses, int nivel)
    {
        if (meses.Count == 0) return 0m;
        var minimo = Math.Min(0m, meses.Min(ponto => ponto.Saldo));
        var maximo = Math.Max(0m, meses.Max(ponto => ponto.Saldo));
        return maximo - (maximo - minimo) * nivel / 4m;
    }

    public static string PontosSaldo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses) =>
        string.Join(" ", meses.Select((ponto, indice) => $"{92 + indice * 118},{SvgNumero(YSaldo(meses, ponto.Saldo))}"));

    public static string PontosAreaSaldo(IReadOnlyList<PontoEvolucaoFinanceiraDto> meses)
    {
        if (meses.Count == 0) return string.Empty;
        var pontos = meses.Select((ponto, indice) => $"{92 + indice * 118},{SvgNumero(YSaldo(meses, ponto.Saldo))}").ToList();
        var linhaZero = SvgNumero(YSaldo(meses, 0m));
        return $"92,{linhaZero} {string.Join(" ", pontos)} {92 + (pontos.Count - 1) * 118},{linhaZero}";
    }

    public static IReadOnlyList<DashboardHoverGroup> ObterGruposHoverFluxo(
        IReadOnlyList<PontoEvolucaoFinanceiraDto> meses,
        PontoEvolucaoFinanceiraDto ponto,
        int indice,
        double x)
    {
        var mes = NomeMes(ponto.Mes);
        var saldoMes = SaldoDoMes(ponto);
        var itens = new[]
        {
            new DashboardHoverItem("income", "Receita", "income-point", "#22c55e", ponto.Receitas, x, YFluxo(meses, ponto.Receitas), $"Receita: {ponto.Receitas.ToString("C", CulturaPtBr)}"),
            new DashboardHoverItem("expense", "Despesa", "expense-point", "#f87171", ponto.Despesas, x, YFluxo(meses, ponto.Despesas), $"Despesa: {ponto.Despesas.ToString("C", CulturaPtBr)}"),
            new DashboardHoverItem("balance", "Saldo do mês", "balance-point", "#60a5fa", saldoMes, x, YFluxo(meses, saldoMes), $"Saldo do mês: {saldoMes.ToString("C", CulturaPtBr)}")
        }
        .OrderBy(item => item.Y)
        .ThenBy(item => item.Chave, StringComparer.Ordinal)
        .ToList();

        var clusters = new List<List<DashboardHoverItem>>();
        foreach (var item in itens)
        {
            if (clusters.Count == 0 || item.Y - clusters[^1][^1].Y > 14d)
                clusters.Add([item]);
            else
                clusters[^1].Add(item);
        }

        var totalMeses = meses.Count;
        var resultado = new List<DashboardHoverGroup>(clusters.Count);
        foreach (var cluster in clusters)
        {
            var ajustados = cluster;
            if (cluster.Count == 2 && Math.Abs(cluster[0].Y - cluster[1].Y) <= 8d)
            {
                ajustados = [cluster[0] with { X = x - 3.5d }, cluster[1] with { X = x + 3.5d }];
            }
            else if (cluster.Count == 3 && cluster.Max(i => i.Y) - cluster.Min(i => i.Y) <= 12d)
            {
                ajustados = [cluster[0] with { X = x - 4.5d }, cluster[1] with { X = x }, cluster[2] with { X = x + 4.5d }];
            }

            var minY = ajustados.Min(i => i.Y);
            var maxY = ajustados.Max(i => i.Y);
            var centroY = (minY + maxY) / 2d;
            const double cardWidth = 176d;
            var cardHeight = 10d + ajustados.Count * 16d;
            var cardX = indice == 0
                ? x - 14d
                : indice == totalMeses - 1
                    ? x - cardWidth + 14d
                    : x - cardWidth / 2d;
            var cardY = minY - cardHeight - 10d >= 6d
                ? minY - cardHeight - 10d
                : maxY + 10d;
            var tooltipNativo = $"{mes} · {string.Join(" | ", ajustados.Select(i => i.TextoHover))}";
            resultado.Add(new DashboardHoverGroup(ajustados, centroY, cardX, cardY, cardWidth, cardHeight, tooltipNativo));
        }

        return resultado;
    }

    public static DashboardHoverGroup ObterGrupoHoverSaldo(
        IReadOnlyList<PontoEvolucaoFinanceiraDto> meses,
        PontoEvolucaoFinanceiraDto ponto,
        int indice,
        double x)
    {
        var y = YSaldo(meses, ponto.Saldo);
        var item = new DashboardHoverItem("balance", "Saldo acumulado", "balance-point", "#60a5fa", ponto.Saldo, x, y, $"Saldo acumulado: {ponto.Saldo.ToString("C", CulturaPtBr)}");
        var totalMeses = meses.Count;
        const double cardWidth = 198d;
        const double cardHeight = 26d;
        var cardX = indice == 0
            ? x - 14d
            : indice == totalMeses - 1
                ? x - cardWidth + 14d
                : x - cardWidth / 2d;
        var cardY = y - cardHeight - 10d >= 6d
            ? y - cardHeight - 10d
            : y + 10d;
        return new DashboardHoverGroup([item], y, cardX, cardY, cardWidth, cardHeight, string.Empty);
    }
}
