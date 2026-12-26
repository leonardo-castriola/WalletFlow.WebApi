# Runbook Operacional — WalletFlow

Este documento orienta operações de produção, diagnóstico de incidentes, backup/restauração e rotação de segredos da stack `WalletFlow`.

---

## 1. Endpoints de Saúde e Diagnóstico

Ambos os serviços (`walletflow-api` e `walletflow-blazor`) expõem:

- **`/health/live`**: verifica apenas se o processo está de pé (não acessa o banco SQLite).
- **`/health/ready`**: verifica conectividade real com o SQLite (`/data/Wallet.db`).
- **`/health`**: alias compatível com healthchecks Docker.

### Rastreamento por `X-Correlation-ID`
- Em produção (`ASPNETCORE_ENVIRONMENT=Production`), os logs são emitidos em **JSON estruturado** (`UtcTimestamp` + `Scopes`).
- Toda requisição recebe ou propaga o cabeçalho `X-Correlation-ID` do Blazor até a API, registrado em `Scopes.CorrelationId` nos logs e devolvido no `traceId` de respostas de erro (`ProblemDetails`).

```bash
# Filtrar logs de uma requisição específica nos dois serviços
docker logs walletflow-blazor 2>&1 | grep "<CORRELATION_ID>"
docker logs walletflow-api 2>&1 | grep "<CORRELATION_ID>"
```

---

## 2. Backup e Restauração Criptografada

A aplicação possui **dois mecanismos complementares** de backup — atenção ao formato antes de restaurar:

| Origem | Extensão | Algoritmo | Conteúdo | Como restaurar |
| --- | --- | --- | --- | --- |
| `scripts/backup-sqlite.sh` (agendado e `--pre-migrate`) | `.tar.gz.enc` (+ `.sha256`) | OpenSSL `aes-256-cbc` (PBKDF2, 600k iterações) | `Wallet.db` + `dpkeys/` | `scripts/restore-sqlite.sh` |
| `SqliteBackupService.cs` (pré-migração em C#) | `.db.enc` (+ `.sha256`) | `AesGcm` com cabeçalho `WFBK01` (PBKDF2, 600k iterações) | Snapshot `Wallet.db` | `SqliteBackupService.RestoreEncryptedBackupAsync(...)` |

### Procedimento de restauração (`.tar.gz.enc`)
1. Pare API e Blazor para evitar escrita concorrente durante a substituição do arquivo:
   ```bash
   docker compose stop walletflow-blazor walletflow-api
   ```
2. Execute a restauração validando SHA-256 e `PRAGMA integrity_check`:
   ```bash
   docker compose run --rm --entrypoint /bin/sh \
     -e BACKUP_ENCRYPTION_KEY \
     -v walletflowwebapi_walletflow-data:/data \
     -v ./backups:/backups:ro \
     -v ./scripts:/scripts:ro \
     walletflow-backup -c "apk add --no-cache sqlite tar openssl coreutils >/dev/null && /bin/sh /scripts/restore-sqlite.sh /backups/<ARQUIVO>.tar.gz.enc /data && chown -R 1654:1654 /data"
   ```
3. Suba novamente os serviços e valide `/health/ready`:
   ```bash
   docker compose up -d --wait
   ```

---

## 3. Rotação de Segredos

### `AUTHENTICATION_API_KEY` e `AUTHENTICATION_JWT_SIGNING_KEY`
Ambos são compartilhados entre `walletflow-api` e `walletflow-blazor`. Tokens JWT internos têm validade de **3 minutos**.

1. Gere novas chaves aleatórias fortes (mínimo 32 bytes para JWT).
2. Atualize os valores em `.env` no servidor.
3. Recrie os dois serviços juntos (`walletflow-api` e `walletflow-blazor`):
   ```bash
   ./scripts/preflight-check.sh
   docker compose up -d --wait walletflow-api walletflow-blazor
   ```
4. Sessões autenticadas no navegador (cookie Identity) permanecem válidas enquanto `/data/dpkeys` for preservado.

### `BACKUP_ENCRYPTION_KEY`
- Antes de rotacionar, registre no cofre de segredos a chave anterior associada à data dos backups antigos (necessária para restaurar arquivos gerados antes da rotação).
- Atualize `BACKUP_ENCRYPTION_KEY` em `.env` e recrie `walletflow-api`, `walletflow-backup` e `walletflow-pre-migrate-backup`.

---

## 4. Recuperação do Relatório Financeiro Mensal (`MonthlyReportDeliveries`)

O `MonthlyFinancialReportDispatcher` usa a máquina de estados:
- **`Pending`**: entrega reservada antes da chamada SMTP. Se o container reiniciar no meio do envio, o registro permanece `Pending` para evitar e-mail duplicado.
- **`Sent`**: envio concluído com sucesso (`SentAtUtc` preenchido).
- **`Failed`**: erro explícito de SMTP (`LastError` registrado); tenta novamente automaticamente até `AttemptCount < 3`.

### Inspecionar falhas ou entregas travadas
```bash
docker exec walletflow-api sqlite3 /data/Wallet.db \
  "SELECT UserId, Year, Month, Status, AttemptCount, LastAttemptAtUtc, LastError FROM MonthlyReportDeliveries WHERE Status != 'Sent';"
```

### Reprocessar manualmente após corrigir o SMTP (somente após confirmar que o e-mail não foi entregue)
```bash
docker exec walletflow-api sqlite3 /data/Wallet.db \
  "UPDATE MonthlyReportDeliveries SET Status = 'Failed', AttemptCount = 0, LastError = NULL WHERE Year = 2026 AND Month = 11 AND Status IN ('Failed', 'Pending');"
```
