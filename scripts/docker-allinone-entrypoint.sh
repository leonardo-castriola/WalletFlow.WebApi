#!/bin/sh
set -eu

DATA_DIR="${DATA_DIR:-/data}"
SECRETS_FILE="$DATA_DIR/.allinone-secrets"

mkdir -p "$DATA_DIR" "$DATA_DIR/dpkeys"

generate_hex_secret() {
    od -An -tx1 -N32 /dev/urandom | tr -d ' \n'
}

# Reutiliza segredos persistidos no volume /data quando nao forem informados por ambiente
if [ -f "$SECRETS_FILE" ]; then
    # shellcheck disable=SC1090
    . "$SECRETS_FILE"
fi

if [ -z "${Authentication__ApiKey:-}" ]; then
    Authentication__ApiKey="${GENERATED_API_KEY:-$(generate_hex_secret)}"
fi

if [ -z "${Authentication__Jwt__SigningKey:-}" ]; then
    Authentication__Jwt__SigningKey="${GENERATED_JWT_KEY:-$(generate_hex_secret)}"
fi

if [ ! -f "$SECRETS_FILE" ]; then
    umask 077
    cat > "$SECRETS_FILE" <<EOF
GENERATED_API_KEY='$Authentication__ApiKey'
GENERATED_JWT_KEY='$Authentication__Jwt__SigningKey'
EOF
fi

export ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Development}"
export ConnectionStrings__DefaultConnection="${ConnectionStrings__DefaultConnection:-Data Source=$DATA_DIR/Wallet.db}"
export DataProtection__KeysDirectory="${DataProtection__KeysDirectory:-$DATA_DIR/dpkeys}"
export Authentication__ApiKey
export Authentication__Jwt__SigningKey
export Authentication__Jwt__Issuer="${Authentication__Jwt__Issuer:-WalletFlow}"
export Authentication__Jwt__Audience="${Authentication__Jwt__Audience:-WalletFlow.Api}"
export Identity__RequireConfirmedEmail="${Identity__RequireConfirmedEmail:-false}"
export Filters__TimeZoneId="${Filters__TimeZoneId:-America/Sao_Paulo}"
export Reports__Monthly__Enabled="${Reports__Monthly__Enabled:-false}"
export Reports__Monthly__TimeZoneId="${Reports__Monthly__TimeZoneId:-America/Sao_Paulo}"

API_PORT="${API_PORT:-5250}"
BLAZOR_PORT="${BLAZOR_PORT:-5087}"
export Api__BaseUrl="${Api__BaseUrl:-http://127.0.0.1:${API_PORT}/}"

API_PID=""
BLAZOR_PID=""

cleanup() {
    echo "[walletflow] Encerrando servicos..."
    [ -n "$BLAZOR_PID" ] && kill -TERM "$BLAZOR_PID" 2>/dev/null || true
    [ -n "$API_PID" ] && kill -TERM "$API_PID" 2>/dev/null || true
    wait 2>/dev/null || true
}

trap cleanup INT TERM

echo "[walletflow] Iniciando WalletFlow API na porta ${API_PORT} (${ASPNETCORE_ENVIRONMENT})..."
(
    cd /app/api
    exec env ASPNETCORE_URLS="http://+:${API_PORT}" Database__AutoMigrate="true" dotnet WalletFlow.dll
) &
API_PID=$!

echo "[walletflow] Aguardando WalletFlow API responder em /health..."
READY=0
for _ in $(seq 1 60); do
    if ! kill -0 "$API_PID" 2>/dev/null; then
        echo "[walletflow] ERRO: WalletFlow API encerrou durante a inicializacao." >&2
        exit 1
    fi
    if curl -fsS "http://127.0.0.1:${API_PORT}/health" >/dev/null 2>&1; then
        READY=1
        break
    fi
    sleep 1
done

if [ "$READY" -ne 1 ]; then
    echo "[walletflow] ERRO: Timeout aguardando /health da WalletFlow API." >&2
    cleanup
    exit 1
fi

echo "[walletflow] API saudavel. Iniciando WalletFlow Blazor na porta ${BLAZOR_PORT}..."
(
    cd /app/blazor
    exec env ASPNETCORE_URLS="http://+:${BLAZOR_PORT}" Database__AutoMigrate="false" dotnet WalletFlow.Blazor.dll
) &
BLAZOR_PID=$!

# Monitora ambos os processos; encerra o container se algum deles cair
while kill -0 "$API_PID" 2>/dev/null && kill -0 "$BLAZOR_PID" 2>/dev/null; do
    sleep 2
done

echo "[walletflow] Um dos servicos foi encerrado. Finalizando container..." >&2
cleanup
exit 1
