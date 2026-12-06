# Caso Técnico — Sistema de Rotinas Industriais (CR Digital)

Este repositório contém o ambiente e a especificação para o desafio técnico de modernização do CR Digital, módulo de gestão de rotinas e excelência operacional industrial.

O sistema simula rituais de governança operacional de plantas industriais, cobrindo reuniões N1–N5, controle de presença, cronometragem por pilares operacionais, monitoramento de quatro indicadores industriais (Delay, Speed Loss, Waste e OEE), apontamento de anomalias (PIAPS), escalonamento hierárquico rastreável e acompanhamento de planos de ação.

> **Importante:** Todos os dados contidos neste repositório são fictícios e gerados sinteticamente para fins de avaliação técnica, não representando informações nem código proprietário.

---

## 1. Conteúdo do Repositório

- `docker-compose.yml`: Orquestração do banco de dados relacional PostgreSQL 16 no serviço `pgr-postgres`, com banco `pgr_teste`, usuário `pgr_dev`, senha `pgr_dev_password` e porta mapeada via `PGR_DB_PORT` (padrão: `55432`).
- `sql/schema.sql`: Definição estrutural das tabelas e relacionamentos do banco de dados inicial.
- `sql/dados/`: Massa de dados sintéticos em formato CSV com volume expressivo para teste de carga.
- `scripts/gerar-dados.js`: Gerador autônomo de dados mock em Node.js (sem dependências externas), com suporte a semente determinística (ex.: `SEED=20261130 node scripts/gerar-dados.js`).
- `scripts/carga.sh`: Script automatizado para Linux/macOS que inicializa o container, aguarda prontidão do banco, aplica o esquema e executa a carga de dados.
- `scripts/carga.ps1`: Script equivalente para Windows PowerShell com as mesmas etapas automatizadas de carga.
- `legado/`: Implementação de referência funcional existente, executando na porta `3300`, útil para inspecionar os contratos de dados e o comportamento esperado.
- `docs/use-cases.md`: Especificação aprofundada dos casos de uso, regras de negócio e jornadas operacionais do CR Digital.

---

## 2. Como Executar o Ambiente

### Pré-requisitos
- Docker e Docker Compose instalados e em execução.
- Node.js (versão 20 ou superior).
- .NET 8 SDK para compilar e executar a aplicação de referência existente em `legado/`.

### Inicialização e Carga (Linux / macOS / WSL)

```bash
# 1. Gerar os dados sintéticos (caso deseje regenerar a massa de dados)
node scripts/gerar-dados.js

# 2. Subir o banco de dados e carregar os dados
PGR_DB_PORT=55432 ./scripts/carga.sh

# 3. Compilar e iniciar a aplicação de referência .NET 8 (porta padrão: 3300)
dotnet build legado/Legado.csproj
PORT=3300 dotnet run --project legado
```

### Inicialização e Carga (Windows PowerShell)

```powershell
# 1. Gerar os dados sintéticos
node .\scripts\gerar-dados.js

# 2. Configurar a porta e executar a carga
$env:PGR_DB_PORT = "55432"
.\scripts\carga.ps1

# 3. Compilar e iniciar a aplicação de referência .NET 8
$env:PORT = "3300"
dotnet build .\legado\Legado.csproj
dotnet run --project .\legado
```

---

## 3. Contratos da API de Referência

A aplicação disponibiliza os seguintes endpoints de consulta na porta configurada (padrão `3300`):

- `GET /health` — Verificação de integridade operacional do serviço e conexão com o banco.
- `GET /api/reunioes` — Listagem de reuniões cadastradas (suporta filtros opcionais `?plantaId=<id>` e `?nivel=<N1..N5>`), com resumo de presença, PIAPS e planos em aberto.
- `GET /api/dashboard/:plantaId` — Painel com snapshots e detalhamento dos 4 KPIs da planta (Delay, Speed Loss, Waste, OEE), incluindo metas, overrides, acumulados e semáforo.
- `GET /api/piaps` — Listagem de anomalias operacionais (PIAPS) com autor, cadeia de escalonamento e comentários.
- `GET /api/escalonamentos` — Listagem da trilha de escalonamentos N1→N5 com vínculo ao registro anterior (`campo_escalonado_id`) e resumo do PIAP.
- `GET /api/reunioes/:id/resumo` — Síntese completa de uma reunião (dados cadastrais, lista de presença, pilares com cronômetro, indicadores, planos de ação, anomalias e comentários).

Exemplo de verificação rápida:

```bash
curl http://localhost:3300/health
curl http://localhost:3300/api/reunioes
curl http://localhost:3300/api/dashboard/1
curl http://localhost:3300/api/piaps
curl http://localhost:3300/api/escalonamentos
curl http://localhost:3300/api/reunioes/1/resumo
```

Consulte o documento `docs/use-cases.md` para a descrição detalhada das regras e fluxos de cada funcionalidade.

---

## 4. O Desafio Técnico

A implementação atual na pasta `legado/` foi construída de forma direta e sem otimizações, apresentando consultas ineficientes ao banco, alta complexidade e lentidão no processamento.

Sua missão é desenvolver uma nova solução de backend que substitua a aplicação de referência, atendendo aos seguintes requisitos:

1. **Stack Tecnológica:**
   - Escolha livre entre **.NET 10 LTS (C#)** ou **Node.js (TypeScript)** para o backend. A aplicação de referência existente em `legado/` usa .NET 8; caso escolha C#, a nova solução deve mirar .NET 10 LTS.
2. **Escopo de Interface (Frontend):**
   - Opcional para candidatos com foco exclusivo em backend.
   - Obrigatório para candidatos com foco em fullstack ou frontend (construir interface que consuma os endpoints ou simule as interações do CR Digital).
3. **Eficiência e Performance:**
   - Estruturar consultas ao banco de dados e agregações de forma rápida e escalável, mitigando tempos de resposta elevados e sobrecarga no PostgreSQL.
4. **Testes Automatizados:**
   - Suíte de testes unitários cobrindo as regras de negócio centrais e tratamento de erros é obrigatória. Testes de integração são recomendados.
5. **Documentação de Decisões:**
   - Inclua um arquivo `DECISOES.md` (ou seção dedicada no README da sua solução) explicando as escolhas técnicas, estratégias de otimização adotadas e trade-offs avaliados.
6. **Critérios de Entrega:**
   - Forneça instruções claras e reproduzíveis para compilação, execução da aplicação e execução dos testes automatizados.
