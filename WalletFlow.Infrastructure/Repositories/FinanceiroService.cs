using Microsoft.EntityFrameworkCore;
using WalletFlow.Domain.Enums;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Application.Abstractions;
using System.Linq;
using System.Threading.Tasks;

namespace WalletFlow.Infrastructure.Repositories
{
    public class FinanceiroService : IFinanceiroService
    {
        private readonly WalletDbContext _context;

        public FinanceiroService(WalletDbContext context)
        {
            _context = context;
        }

        public async Task<decimal> CalcularSaldoConsolidadoAsync(string userId, CancellationToken cancellationToken = default)
        {
            if (_context.Database.IsNpgsql())
            {
                return await _context.Transacoes.AsNoTracking()
                    .Where(t => t.UserId == userId)
                    .SumAsync(t => t.Tipo == TipoTransacao.Receita ? t.Valor : -t.Valor, cancellationToken);
            }

            // SQLite stores decimal values as TEXT. Convert each validated currency
            // amount to integer cents before summing, avoiding floating point totals.
            var centavos = await _context.Database.SqlQuery<long>(
                    $"SELECT COALESCE(SUM(CASE WHEN Tipo = 1 THEN CAST(ROUND(CAST(Valor AS REAL) * 100) AS INTEGER) WHEN Tipo = 0 THEN -CAST(ROUND(CAST(Valor AS REAL) * 100) AS INTEGER) ELSE 0 END), 0) AS Value FROM Transacoes WHERE UserId = {userId}")
                .SingleAsync(cancellationToken);

            return centavos / 100m;
        }
    }
}
