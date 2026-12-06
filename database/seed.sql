\copy planta(id,nome,codigo,ativa) FROM '/seed/planta.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy pessoa(id,nome,email,cargo,planta_id) FROM '/seed/pessoa.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy pilar(id,descricao,ordem) FROM '/seed/pilar.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy indicador(id,nome,unidade,meta,limite_verde,limite_amarelo) FROM '/seed/indicador.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy reuniao(id,planta_id,nivel,data_reuniao,dia_semana,inicio,fim,status,campo_timer_segundos,resumo_texto) FROM '/seed/reuniao.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy reuniao_usuario(reuniao_id,pessoa_id,presente,papel) FROM '/seed/reuniao_usuario.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy reuniao_pilar(reuniao_id,pilar_id,timer_segundos,observacao) FROM '/seed/reuniao_pilar.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy indicador_valor(id,planta_id,reuniao_id,indicador_id,periodo,real,acumulado,override_valor,origem,payload) FROM '/seed/indicador_valor.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy meta_indicador(id,planta_id,indicador_id,periodo,valor,tipo_periodo) FROM '/seed/meta_indicador.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy dashboard_snapshot(id,planta_id,periodo,delay,speed_loss,waste,oee,kpi_json,recalculado) FROM '/seed/dashboard_snapshot.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy plano_acao(id,reuniao_id,planta_id,dono_id,descricao,prazo,status,semaforo,concluido) FROM '/seed/plano_acao.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy piap(id,planta_id,reuniao_id,criado_por,problema,impacto,acao_imediata,top3,go_and_see,suporte_solicitado,status,criado_em) FROM '/seed/piap.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy escalonamento(id,piap_id,nivel_origem,nivel_destino,campo_escalonado_id,motivo,criado_em) FROM '/seed/escalonamento.csv' WITH (FORMAT csv, HEADER true, NULL '')
\copy comentario(id,entidade_tipo,entidade_id,pessoa_id,texto,criado_em) FROM '/seed/comentario.csv' WITH (FORMAT csv, HEADER true, NULL '')

SELECT setval(pg_get_serial_sequence('planta', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM planta;
SELECT setval(pg_get_serial_sequence('pessoa', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM pessoa;
SELECT setval(pg_get_serial_sequence('pilar', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM pilar;
SELECT setval(pg_get_serial_sequence('indicador', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM indicador;
SELECT setval(pg_get_serial_sequence('reuniao', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM reuniao;
SELECT setval(pg_get_serial_sequence('indicador_valor', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM indicador_valor;
SELECT setval(pg_get_serial_sequence('meta_indicador', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM meta_indicador;
SELECT setval(pg_get_serial_sequence('dashboard_snapshot', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM dashboard_snapshot;
SELECT setval(pg_get_serial_sequence('plano_acao', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM plano_acao;
SELECT setval(pg_get_serial_sequence('piap', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM piap;
SELECT setval(pg_get_serial_sequence('escalonamento', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM escalonamento;
SELECT setval(pg_get_serial_sequence('comentario', 'id'), COALESCE(MAX(id), 1), COUNT(*) > 0) FROM comentario;