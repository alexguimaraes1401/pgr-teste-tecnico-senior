#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"; PORT="${PGR_DB_PORT:-55432}"
command -v docker >/dev/null || { echo 'Erro: Docker não encontrado' >&2; exit 1; }
command -v node >/dev/null || { echo 'Erro: Node não encontrado' >&2; exit 1; }
node "$ROOT/scripts/gerar-dados.js" "${SEED:-20261130}"
docker compose -f "$ROOT/docker-compose.yml" up -d pgr-postgres
for i in {1..40}; do docker compose -f "$ROOT/docker-compose.yml" exec -T pgr-postgres pg_isready -U pgr_dev -d pgr_teste >/dev/null 2>&1 && break; sleep 2; done
docker compose -f "$ROOT/docker-compose.yml" exec -T pgr-postgres pg_isready -U pgr_dev -d pgr_teste >/dev/null
docker compose -f "$ROOT/docker-compose.yml" exec -T pgr-postgres psql -v ON_ERROR_STOP=1 -U pgr_dev -d pgr_teste < "$ROOT/sql/schema.sql"
docker compose -f "$ROOT/docker-compose.yml" exec -T pgr-postgres psql -v ON_ERROR_STOP=1 -U pgr_dev -d pgr_teste -c 'TRUNCATE TABLE comentario,escalonamento,piap,plano_acao,dashboard_snapshot,meta_indicador,indicador_valor,reuniao_pilar,reuniao_usuario,reuniao,pilar,indicador,pessoa,planta RESTART IDENTITY CASCADE;'
for spec in 'planta:id,nome,codigo,ativa' 'pessoa:id,nome,email,cargo,planta_id' 'pilar:id,descricao,ordem' 'indicador:id,nome,unidade,meta,limite_verde,limite_amarelo' 'reuniao:id,planta_id,nivel,data_reuniao,dia_semana,inicio,fim,status,campo_timer_segundos,resumo_texto' 'reuniao_usuario:reuniao_id,pessoa_id,presente,papel' 'reuniao_pilar:reuniao_id,pilar_id,timer_segundos,observacao' 'indicador_valor:id,planta_id,reuniao_id,indicador_id,periodo,real,acumulado,override_valor,origem,payload' 'meta_indicador:id,planta_id,indicador_id,periodo,valor,tipo_periodo' 'dashboard_snapshot:id,planta_id,periodo,delay,speed_loss,waste,oee,kpi_json,recalculado' 'plano_acao:id,reuniao_id,planta_id,dono_id,descricao,prazo,status,semaforo,concluido' 'piap:id,planta_id,reuniao_id,criado_por,problema,impacto,acao_imediata,top3,go_and_see,suporte_solicitado,status,criado_em' 'escalonamento:id,piap_id,nivel_origem,nivel_destino,campo_escalonado_id,motivo,criado_em' 'comentario:id,entidade_tipo,entidade_id,pessoa_id,texto,criado_em'; do table=${spec%%:*}; cols=${spec#*:}; docker compose -f "$ROOT/docker-compose.yml" exec -T pgr-postgres psql -v ON_ERROR_STOP=1 -U pgr_dev -d pgr_teste -c "COPY $table($cols) FROM STDIN WITH (FORMAT csv, HEADER true, NULL '');" < "$ROOT/sql/dados/$table.csv"; done
echo "Carga concluída na porta $PORT"
