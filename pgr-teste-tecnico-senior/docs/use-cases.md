# Casos de Uso do Sistema de Rotinas Industriais (CR Digital)

Este documento descreve as regras de negócio, jornadas operacionais e especificações funcionais do módulo de rotinas industriais (CR Digital), servindo como base para a reconstrução do sistema.

---

## 1. Visão Geral do Domínio

O CR Digital é o núcleo operacional de gestão de rotinas diárias e periódicas em complexos industriais. A operação é estruturada em níveis hierárquicos de governança:

- **N1 — Operação e Chão de Fábrica:** Equipes de turno, operadores de máquinas, técnicos de processo e supervisores imediatos. O foco é a estabilidade de curto prazo, resposta rápida a desvios operacionais e cumprimento de rotina de turno.
- **N2 — Coordenação de Área:** Coordenadores de produção e manutenção, engenheiros de processo. O foco é a integração intra-área, desbloqueio de recursos técnicos e tratativa de problemas reincidentes.
- **N3 — Gerência de Área / Manufatura:** Gerentes de setor e especialistas seniores. O foco é o balanceamento de metas semanais e mensais, priorização orçamentária e alocação de suporte especializado.
- **N4 — Gerência Geral da Planta:** Liderança executiva da unidade fabril. O foco é a performance global integrada da planta, disponibilidade fabril e atendimento à demanda.
- **N5 — Diretoria Corporativa / Executiva:** Visão multi-plantas, direcionamento estratégico global e alocação de investimentos estruturantes.

---

## 2. Jornadas Operacionais e Regras de Negócio

### 2.1 Condução de Reuniões de Rotina (N1 a N5)

As reuniões de rotina são rituais formais e padronizados que ocorrem com frequência definida (diária, semanal ou mensal) conforme o nível hierárquico e a escala operacional.

1. **Abertura e Lista de Presença:**
   - Cada reunião está associada a uma planta fabril e a um nível específico (N1 a N5).
   - Ao iniciar a reunião, registra-se a lista de participantes vinculados à unidade, indicando a presença confirmada e o papel de cada colaborador (ex.: facilitador, secretário, participante, especialista).
2. **Cronometragem Padronizada por Pilares:**
   - A pauta da reunião é dividida em pilares temáticos de excelência operacional (ex.: Segurança, Qualidade, Custo, Entrega, Moral/Gente, Meio Ambiente).
   - Cada pilar possui uma ordem estrita e uma alocação de tempo monitorada por cronômetro (`Campo + Timer`).
   - O facilitador registra anotações específicas e o tempo decorrido em segundos em cada pilar.
3. **Encerramento e Registro de Síntese:**
   - Ao término dos pilares, a reunião é concluída, apurando o tempo total empregado, o resumo textual dos tópicos tratados e as deliberações acordadas.

### 2.2 Monitoramento e Apuração de Indicadores (KPIs)

A saúde do processo produtivo é avaliada continuamente por quatro indicadores centrais:

1. **Delay (Atrasos Operacionais):** Mede o tempo decorrido em paradas não planejadas, lentidões de processo ou desvios em relação à programação de produção planejada.
2. **Speed Loss (Perda de Velocidade):** Avalia a redução de velocidade nominal das linhas produtivas decorrente de micro-paradas, instabilidades mecânicas ou ajustes operacionais.
3. **Waste (Desperdício / Refugo):** Quantifica o volume de matéria-prima perdida, aparas, refugos e produto fora de especificação gerados durante a produção.
4. **OEE (Overall Equipment Effectiveness / Eficiência Global dos Equipamentos):** Índice integrador que combina Disponibilidade, Performance e Qualidade para indicar o percentual de tempo produtivo real de classe mundial.

#### Regras de Apuração:
- **Metas e Semáforos:** Cada indicador possui meta estabelecida para o período, além de faixas de tolerância:
  - *Verde:* Operação dentro ou acima da meta de excelência.
  - *Amarelo:* Operação em faixa de alerta; exige monitoramento e contenção preventiva.
  - *Vermelho:* Meta violada; exige abertura obrigatória de tratativa e plano de ação.
- **Realizados e Acumulados:** Os valores são calculados no fechamento do período e agrupados em acumulados temporais (diário, mensal, trimestral e anual).
- **Tratativas de Contingência e Overrides:** Em situações atípicas (ex.: falha de telemetria, medição em contingência por parada de rede), o gestor pode lançar um valor de override com justificativa registrada, preservando o valor original para auditoria.
- **Reprocessamento Histórico:** O sistema deve permitir o recalculo de períodos retroativos caso medições laboratoriais ou fiscais fechem números definitivos posteriormente.
- **Cascateamento Hierárquico:** Desvios operacionais verificados no nível N1 acumulam-se e impactam os painéis de controle dos níveis superiores (N2 a N5), permitindo visibilidade transversal dos gargalos da planta.

### 2.3 Captura e Gestão de Problemas (PIAPS)

O fluxo PIAPS é o mecanismo padronizado para registro e tratamento rápido de anomalias detectadas no turno operacional:

1. **Registro Estruturado:**
   - **Problema:** Descrição objetiva da anomalia verificada (o que aconteceu, onde e quando).
   - **Impacto:** Consequência direta na operação (ex.: perda de produção, risco de segurança, geração de refugo, parada de linha).
   - **Ação Imediata:** Medida de contenção de curto prazo executada no ato para estancar o desvio.
2. **Priorização e Metodologia:**
   - **Top 3:** Identificação dos três problemas mais críticos do turno para priorização de recursos imediatos.
   - **Go & See (Genchi Genbutsu):** Marcação de anomalias que exigem verificação in loco no chão de fábrica por engenheiros ou coordenadores antes da definição de ações definitivas.
   - **Pedido de Suporte:** Acionamento formal de áreas de interface (ex.: Manutenção Central, Confiabilidade, Suprimentos, Segurança do Trabalho) quando a resolução transcende a autoridade do turno local.
3. **Status de Evolução:**
   - Cada registro transita entre estados operacionais (ex.: Aberto, Em Análise, Em Tratativa, Concluído).

### 2.4 Escalonamento Hierárquico Rastreável (N1 → N5)

Quando um problema registrado em reunião de nível inferior não pode ser solucionado com os recursos locais ou atinge limites críticos, ele é escalonado:

1. **Critérios de Subida:**
   - Ausência de resolução após prazo regulamentar.
   - Necessidade de aprovação de investimento, contratação externa ou parada geral de linha.
   - Reincidência de anomalia sistêmica entre múltiplos turnos ou áreas.
2. **Rastreabilidade Ponta a Ponta:**
   - Cada evento de escalonamento registra o nível de origem, o nível de destino e a justificativa formal.
   - O vínculo com a anomalia original é garantido através do identificador de rastreio (`campo_escalonado_id`), permitindo navegar pela cadeia de subida desde o operador até a gerência ou diretoria.
3. **Encerramento Integrado:**
   - A resolução aprovada no nível superior reverbera de volta ao registro de origem, notificando a equipe que originou o chamado.

### 2.5 Planos de Ação da Rotina

Planos de ação são os compromissos formais pactuados durante as reuniões de rotina para mitigar causas fundamentais de problemas e desvios de KPIs:

1. **Atributos Essenciais:**
   - **Dono Nominal:** Uma única pessoa responsável pela coordenação e execução da ação.
   - **Prazo Fixo:** Data limite improrrogável para conclusão.
   - **Descrição da Ação:** Detalhamento da contramedida definitiva.
   - **Vínculo Operacional:** Conexão direta com a reunião em que a ação foi deliberada e, quando aplicável, com a anomalia específica do PIAPS.
2. **Acompanhamento de Status e Semáforo:**
   - O status da ação (Não Iniciado, Em Andamento, Concluído, Cancelado) e o semáforo de cumprimento de prazo (No Prazo, Em Atenção, Em Atraso) são revisados no início de cada ritual de rotina subsequente.

---

## 3. Especificação Funcional das Rotas de Consulta

A implementação deve fornecer respostas estruturadas em JSON nos seguintes contratos de API:

### 3.1 Verificação de Disponibilidade
- **Rota:** `GET /health`
- **Finalidade:** Healthcheck para sondas de monitoramento e orquestradores.
- **Resposta Esperada:** Código HTTP 200 contendo status operacional do serviço e identificador do componente.

### 3.2 Listagem de Reuniões
- **Rota:** `GET /api/reunioes`
- **Parâmetros de Consulta (Query Params):**
  - `plantaId` (opcional): Filtro pelo identificador da unidade fabril.
- **Finalidade:** Retornar a listagem de ritos de rotina cadastrados, incluindo nível hierárquico (N1 a N5), data da reunião, dia da semana, horários de início/fim, status e tempo registrado de cronômetro.
- **Resposta Esperada:** Lista em formato JSON contendo os registros compatíveis com os filtros.

### 3.3 Painel de Controle Integrado por Planta
- **Rota:** `GET /api/dashboard/:plantaId`
- **Parâmetros de Rota:**
  - `plantaId`: Identificador numérico da planta industrial.
- **Finalidade:** Fornecer visão unificada dos indicadores operacionais da unidade fabril, cobrindo os 4 KPIs essenciais (Delay, Speed Loss, Waste, OEE) para o período de referência, acompanhados de metadados de apuração.
- **Resposta Esperada:** Coleção de registros de snapshot contendo medições apuradas e detalhamento estruturado dos índices.

### 3.4 Gestão de Desvios Operacionais (PIAPS)
- **Rota:** `GET /api/piaps`
- **Finalidade:** Listar os apontamentos de anomalias industriais registrados nas reuniões, com autor, descrição do problema, impacto mensurado, ação imediata de contenção, marcadores de prioridade (`top3`, `go_and_see`, `suporte_solicitado`), status de resolução, escalonamentos vinculados e comentários recentes.
- **Resposta Esperada:** Coleção de apontamentos estruturados para consulta e triagem de equipes de melhoria.

### 3.5 Trilha de Escalonamentos (N1 → N5)
- **Rota:** `GET /api/escalonamentos`
- **Finalidade:** Expor os eventos de subida hierárquica entre níveis (origem, destino, justificativa e vínculo encadeado via `campo_escalonado_id`), associados ao resumo do PIAP correspondente.
- **Resposta Esperada:** Coleção de escalonamentos com rastreabilidade entre níveis.

### 3.6 Resumo Detalhado de Reunião
- **Rota:** `GET /api/reunioes/:id/resumo`
- **Parâmetros de Rota:**
  - `id`: Identificador numérico da reunião.
- **Finalidade:** Fornecer a síntese completa do ritual realizado, agregando em um único documento de retorno:
  - Dados cadastrais da reunião, unidade e síntese textual.
  - Lista de participantes com papel e status de presença.
  - Alocação de tempo e observações registradas por pilar temático.
  - Indicadores apurados na reunião (real, acumulado, override, meta e semáforo).
  - Planos de ação formalizados durante o encontro (com dono e comentários).
  - Apontamentos de anomalias (PIAPS) e seus escalonamentos.
  - Comentários vinculados à reunião.
- **Tratamento de Exceção:** Caso o identificador informado não exista, retornar HTTP 404 com mensagem descritiva de erro.

---

## 4. Requisitos de Eficiência e Volume

A base de dados de suporte simula um ambiente de grande porte industrial, com grande volume de dados históricos distribuídos entre apontamentos, medições contínuas de sensores, atas de reuniões e escalonamentos.

A nova solução deve garantir que as consultas acima sejam executadas com tempos de resposta consistentes e reduzido consumo de recursos, eliminando varreduras redundantes de tabelas e processamentos repetitivos desnecessários.
