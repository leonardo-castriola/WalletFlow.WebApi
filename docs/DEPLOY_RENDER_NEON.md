# Deploy gratuito no Render + Neon Postgres

Esta arquitetura publica o **WalletFlow** com **custo zero** e **dados persistentes**:

- **Render (Free Web Service · Docker · 512 MB RAM):** roda API + Blazor pelo [Dockerfile](../Dockerfile) da raiz, com HTTPS automático, WebSockets e redeploy contínuo a cada `git push`.
- **Neon (Free Serverless Postgres · 0,5 GB):** armazena usuários, transações, orçamentos e entregas fora do container, preservando todos os dados mesmo após hibernação ou novo deploy no Render.

---

## Passo 1 — Criar o banco no Neon (grátis, sem cartão)

1. Acesse <https://console.neon.tech> e entre com sua conta do GitHub.
2. Clique em **New Project** (ex.: nome `walletflow`, região **US East** ou a mais próxima).
3. Na tela inicial do projeto, clique em **Connect** e copie a **Connection string** (com *Pooled connection* ou direta), no formato:
   ```text
   postgresql://neondb_owner:SENHA@ep-xxxx.us-east-2.aws.neon.tech/neondb?sslmode=require
   ```
   *(O WalletFlow detecta automaticamente `postgresql://` / `postgres://`, configura SSL `Require`, cria as tabelas no primeiro boot e aplica retry automático caso o Neon esteja acordando do modo serverless.)*

---

## Passo 2 — Publicar no Render usando o Blueprint (`render.yaml`)

1. Acesse <https://dashboard.render.com> e entre com sua conta do GitHub.
2. Clique em **New +** → **Blueprint**.
3. Selecione o repositório **`WalletFlow.WebApi`** (branch `master`).
4. O Render lerá automaticamente o [render.yaml](../render.yaml) e pedirá apenas a variável:
   - **`DATABASE_URL`**: cole a connection string do Neon copiada no Passo 1.
   *(As chaves `Authentication__ApiKey` e `Authentication__Jwt__SigningKey` são geradas automaticamente pelo Render.)*
5. Clique em **Apply** e aguarde o build do Docker (~3 minutos na primeira vez).

---

## Passo 3 — Acessar e validar

1. Assim que o status ficar **Live**, abra a URL gerada pelo Render (`https://walletflow-xxxx.onrender.com`).
2. Na tela de login, o indicador **Acordando serviços...** mudará para **Sistema Pronto** assim que API e Neon responderem.
3. Crie uma conta em **Criar uma conta**, lance receitas/despesas e teste o painel e o orçamento.
4. Mesmo que o Render hiberne após 15 min sem uso, ao acessar novamente seus dados continuam salvos no Neon.

---

## Observações técnicas

- **Memória (512 MB):** o `render.yaml` configura `DOTNET_GCHeapHardLimit=0xB400000` (180 MB de heap GC por processo) para manter API + Blazor estáveis dentro do plano gratuito.
- **Uso local inalterado:** rodando localmente sem `DATABASE_URL`, o WalletFlow continua usando **SQLite** normalmente.

---

## Opcional — Ativar envio de e-mails grátis no Render (via API HTTP do Brevo)

O plano gratuito do Render bloqueia portas SMTP (`25`, `465` e `587`), mas libera HTTPS (`443`). Para ativar o envio real de extratos em PDF, alertas de orçamento e recuperação de senha:

1. Crie uma conta gratuita em <https://app.brevo.com> (300 e-mails/dia grátis, sem cartão).
2. Em **Senders, Domains & Dedicated IPs → Senders**, valide o e-mail remetente (pode ser o seu Gmail).
3. Em **SMTP & API → API Keys**, gere uma chave de API (`xkeysib-...`).
4. No painel do seu serviço no Render (**Environment → Add Environment Variable**), adicione:
   - `Email__Brevo__ApiKey` = `xkeysib-...`
   - `Email__Brevo__From` = `seu-email-validado@gmail.com`
5. Salve e aguarde o redeploy automático. O WalletFlow detecta `Email__Brevo__ApiKey` e passa a enviar todos os e-mails (incluindo anexos PDF) pela API HTTPS do Brevo.
