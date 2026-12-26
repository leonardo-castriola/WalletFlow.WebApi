using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WalletFlow.Infrastructure.Persistence;

#nullable disable

namespace WalletFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WalletDbContext))]
[Migration("20261226093500_NormalizeTransacaoDataCadastroAndAddCompositeIndexes")]
public sealed class NormalizeTransacaoDataCadastroAndAddCompositeIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Normaliza registros legados de DataCadastro (ex.: com espaço ou offset -03:00/+00:00)
        // para UTC ISO-8601 de largura fixa (yyyy-MM-ddTHH:mm:ss.fffffffZ), permitindo range scans indexados.
        migrationBuilder.Sql(
            """
            UPDATE "Transacoes"
            SET "DataCadastro" = strftime('%Y-%m-%dT%H:%M:%f', "DataCadastro") || '0000Z'
            WHERE "DataCadastro" IS NOT NULL
              AND "DataCadastro" NOT GLOB '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]T[0-9][0-9]:[0-9][0-9]:[0-9][0-9].[0-9][0-9][0-9][0-9][0-9][0-9][0-9]Z';
            """);

        migrationBuilder.DropIndex(
            name: "IX_Transacoes_UserId",
            table: "Transacoes");

        migrationBuilder.CreateIndex(
            name: "IX_Transacoes_DataCadastro",
            table: "Transacoes",
            column: "DataCadastro");

        migrationBuilder.CreateIndex(
            name: "IX_Transacoes_UserId_DataCadastro",
            table: "Transacoes",
            columns: new[] { "UserId", "DataCadastro" });

        migrationBuilder.CreateIndex(
            name: "IX_Transacoes_UserId_Id",
            table: "Transacoes",
            columns: new[] { "UserId", "Id" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Transacoes_DataCadastro",
            table: "Transacoes");

        migrationBuilder.DropIndex(
            name: "IX_Transacoes_UserId_DataCadastro",
            table: "Transacoes");

        migrationBuilder.DropIndex(
            name: "IX_Transacoes_UserId_Id",
            table: "Transacoes");

        migrationBuilder.CreateIndex(
            name: "IX_Transacoes_UserId",
            table: "Transacoes",
            column: "UserId");
    }
}
