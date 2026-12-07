# Decisões Técnicas

## Stack e execução

- Backend em .NET 10 LTS com ASP.NET Core e PostgreSQL.
- Toda a solução deve ser executável por containers, incluindo API e banco de dados, orquestrados pelo Docker Compose.
- Swagger UI documentará e permitirá testar os endpoints; sua exposição será configurável por ambiente.
- A aplicação será um monólito modular. Acesso a dados usará SQL parametrizado via Npgsql para projetar e agregar no banco sem carregar entidades desnecessárias.
- Configuração de conexão e credenciais vêm do ambiente; a aplicação não contém fallback de senha. Compose usa `Production` e binds em loopback por padrão. Swagger fica habilitado somente em `Development`.

## Paginação

As rotas que retornam coleções usarão paginação por cursor para limitar o volume lido, processado e transferido. Esta decisão é específica da nova implementação e não altera os requisitos nem a API legada.

- Cursor opaco, ordenação estável e única por consulta, vinculado aos filtros e à ordenação.
- `pageSize=50` por padrão, com máximo inicial de `200`; ambos serão confirmados por benchmark.
- Envelope consistente: `items`, `nextCursor` e `hasMore`. Não calcular total por padrão.
- Aplicável às coleções de reuniões, snapshots do dashboard, PIAPS e escalonamentos. Healthcheck e resumo de uma reunião não são paginados.
- Erros de cursor ou tamanho inválido terão respostas documentadas no OpenAPI.

## Dashboard e metas

No dashboard, `dias=N` limita a janela aos N snapshots mais recentes da planta antes da paginação, em ordem decrescente de data e ID. Dois snapshots da mesma data ocupam duas posições: `dias=10` não garante dez datas distintas.

No dashboard e no resumo da reunião, entre as metas da mesma planta, indicador e data, vale a de maior ID. O `tipo_periodo` acompanha esse registro; não há preferência por `DIA` ou `MES`. Sem valor numérico nessa meta, usa-se a meta do cadastro do indicador. Alterar a prioridade por periodicidade exige uma decisão de negócio.

## Verificação

Os testes unitários cobrem limites/codificação de cursores e regras de efetividade e semáforo de KPI. O smoke automatizado percorre filtros, páginas seguintes, cursor inválido/incompatível, paginação terminal, respostas 400/404 e os campos de KPI do dashboard e resumo. A comparação com a referência valida conteúdo de reuniões, snapshots, PIAPS, escalonamentos e KPIs do resumo.

O endpoint legado do dashboard limita a oito medições sem ordenação. Essa seleção pode não conter o mesmo ID que a nova consulta, que escolhe deterministicamente a medição de maior ID por planta, indicador e período; portanto, não se afirma paridade desses valores com a resposta legada não determinística.

Um teste concorrente read-only de 10 segundos e 10 workers registrou aproximadamente 997 req/s, sem erros; medianas por rota variaram de 6,98 a 11,54 ms e p95 de 12,84 a 19,64 ms. É uma amostra local curta e sintética, não uma previsão de produção. Para benchmark sequencial e metodologia comparativa, ver `scripts/benchmark.ps1`; para carga concorrente, `scripts/load-test.js`.

### Benchmark local inicial

Com o PostgreSQL, índices e dados sintéticos compartilhados entre os containers, foram realizadas duas requisições de aquecimento e dez medições sequenciais por rota. Os IDs das primeiras páginas foram comparados entre as APIs.

| Rota | Nova mediana (ms) | Legado mediana (ms) |
| --- | ---: | ---: |
| Reuniões | 5,15 | 673,60 |
| Dashboard | 8,55 | 1.156,17 |
| PIAPS | 8,01 | 584,75 |
| Escalonamentos | 5,06 | 229,09 |

Os resultados são locais e sequenciais; não são garantia para produção.

## Cache Redis (adiado)

Redis foi considerado para cache de respostas, mas não será incluído nesta etapa. As medianas locais observadas (5,06–8,55 ms) não demonstram, por si só, que o PostgreSQL seja um gargalo; as medições foram sequenciais e não representam concorrência. Um cache adicionaria um serviço, tráfego de rede e custo de serialização, além de exigir uma política explícita de invalidação.

O risco de dados desatualizados é relevante porque indicadores podem receber overrides e ser reprocessados retroativamente. Um TTL isolado não garante que o dashboard reflita esses ajustes. Redis será reconsiderado se um teste de carga concorrente mostrar saturação ou latência do banco como gargalo, com medições comparativas de p95/p99 e throughput. Antes disso, será necessário definir chaves, invalidação para alterações/reprocessamentos e tolerância de defasagem.

O diretório `pgr-teste-tecnico-senior/` permanece como referência legada e não deve ser alterado pela nova implementação.