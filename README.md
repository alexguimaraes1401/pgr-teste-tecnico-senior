# CR Digital — API

Nova API de consultas operacionais do CR Digital, em .NET 10 e PostgreSQL. O diretório `pgr-teste-tecnico-senior/` contém a referência legada, preservada e executável em container no perfil de benchmark.

## Executar

Requer Docker Desktop com Docker Compose. O `.env` incluído contém apenas valores fictícios para desenvolvimento local e permite iniciar o projeto logo após o clone.

```powershell
docker compose up --build -d
```

- API: http://127.0.0.1:3301
- Swagger UI (Development): http://127.0.0.1:3301/swagger
- Health: http://127.0.0.1:3301/health
- PostgreSQL: `localhost:55433`

O banco é inicializado com schema e dados sintéticos existentes na pasta de referência. Para parar os serviços, use `docker compose down`. Para recriar os dados do zero, `docker compose down -v` remove também o volume do banco.

O `.env` versionado existe exclusivamente para avaliação local: a senha é fictícia, as portas ficam vinculadas a `127.0.0.1` e o ambiente habilita Swagger para desenvolvimento. Em ambientes compartilhados ou produção, forneça credenciais por um gestor de segredos, configure `ASPNETCORE_ENVIRONMENT=Production` e não reutilize esses valores. Arquivos `.env.*` (exceto `.env.example`) permanecem ignorados.

## Melhorias implementadas

- Consultas paginadas por cursor nas coleções de reuniões, snapshots, PIAPs e escalonamentos. `pageSize` padrão 50, máximo 200. Use `nextCursor` apenas na mesma coleção e com os mesmos filtros. Cursores emitidos antes do vínculo por coleção retornam HTTP 400: reinicie pela primeira página, omitindo `cursor`.
- Consultas parametrizadas e agregações no PostgreSQL, reduzindo consultas repetidas por registro. O resumo detalhado é carregado em lotes.
- Dashboard retorna os quatro KPIs por snapshot e aplica metas, overrides disponíveis e semáforos.
- Índices específicos para os filtros, relações e ordenações da API.
- Swagger UI, healthcheck que valida conexão com PostgreSQL e respostas 400/404 nos casos previstos.
- API, banco e execução dos testes automatizados disponíveis em containers.

## Verificação

```powershell
docker compose run --build --rm tests
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/smoke.ps1
```

Os testes unitários cobrem paginação, validação de cursor e regras de efetividade/semafóro dos KPIs. O smoke test verifica filtros, paginação, parâmetros inválidos, respostas 400/404, quatro KPIs, campos do resumo e Swagger.

## Comparação com o legado

O legado pode ser iniciado isoladamente para comparação:

```powershell
docker compose --profile benchmark up --build -d legacy
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/compare.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/benchmark.ps1
```

O comparador verifica IDs e campos estáveis das quatro coleções e compara os valores de KPI do resumo por ID da medição. O endpoint legado do dashboard limita a oito medições sem ordenação; por isso, os valores detalhados dele não são uma referência determinística para a seleção mais recente da nova API.

O benchmark sequencial usa a mesma base PostgreSQL, duas requisições de aquecimento e dez medições por rota. O teste concorrente read-only pode ser executado com Node.js 20 ou superior:

```powershell
node scripts/load-test.js 10 10
```

Os argumentos são concorrência e duração em segundos (padrões: 20 workers e 15 segundos). O script reporta throughput, mediana, p95/p99 e erros por rota. Em uma execução local de 10 segundos e 10 workers, mediu cerca de 997 req/s sem erros; é apenas uma amostra curta com dados sintéticos, não uma capacidade garantida para produção.

| Rota | Nova mediana | Legado mediana | Redução observada |
| --- | ---: | ---: | ---: |
| Reuniões | 5,15 ms | 673,60 ms | 99,24% |
| Dashboard | 8,55 ms | 1.156,17 ms | 99,26% |
| PIAPS | 8,01 ms | 584,75 ms | 98,63% |
| Escalonamentos | 5,06 ms | 229,09 ms | 97,79% |

Resultados são indicativos do ambiente local e da massa sintética; não representam garantia de latência ou capacidade em produção. O método e as decisões estão em `scripts/benchmark.ps1` e `DECISOES.md`.

## Redis

Redis foi avaliado, mas não foi implementado nesta etapa: as medições sequenciais atuais não mostram necessidade de cache, e overrides/reprocessamentos exigem uma estratégia confiável de invalidação para evitar dados desatualizados. A decisão será revista se testes concorrentes identificarem o banco como gargalo.