using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace CrDigitalLegado;

// Nucleo principal de rotinas de reuniao, presenca, pilares e planos de acao do CR Digital
// Historico: criado na versao 1.0 para planta Alfa e estendido para plantas Beta, Gama, Delta e demais unidades
public class GerenciadorCrDigital
{
    public static Dictionary<string, object?> CacheUltimasConsultas = new Dictionary<string, object?>();
    public static Dictionary<long, string> MapaUltimoStatusReuniao = new Dictionary<long, string>();
    public static Dictionary<string, int> ContagemReunioesPorNivel = new Dictionary<string, int>();
    public static List<string> LogsConsolidacaoTurno = new List<string>();
    public static string UltimoErroSilenciado = "";
    public static long UltimoIdReuniaoProcessado = 0;

    private string _connStrLocal;
    private int _tentativasLeitura = 0;
    private bool _usouFallbackPlanta = false;

    public GerenciadorCrDigital()
    {
        _connStrLocal = EstadoGlobalCrDigital.ConnectionStringAtual;
        if (string.IsNullOrWhiteSpace(_connStrLocal))
        {
            EstadoGlobalCrDigital.InicializarConfiguracao();
            _connStrLocal = EstadoGlobalCrDigital.ConnectionStringAtual;
        }
    }

    // Helper generico de execucao SQL concatenado com abertura de nova conexao a cada chamada
    public List<Dictionary<string, object?>> ExecutarSqlBruto(string sql, ContextoExecucaoRotina ctx)
    {
        ctx.IncrementarSql();
        _tentativasLeitura++;
        var linhas = new List<Dictionary<string, object?>>();

        using var conn = new NpgsqlConnection(_connStrLocal);
        conn.Open();
        using var cmd = new NpgsqlCommand(sql, conn);
        cmd.CommandTimeout = 30;
        using var reader = cmd.ExecuteReader();

        while (reader.Read())
        {
            var registro = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var col = 0; col < reader.FieldCount; col++)
            {
                var nomeColuna = reader.GetName(col);
                if (reader.IsDBNull(col))
                {
                    registro[nomeColuna] = null;
                }
                else
                {
                    registro[nomeColuna] = reader.GetValue(col);
                }
            }
            linhas.Add(registro);
        }

        return linhas;
    }

    // Variante com callback mantida por compatibilidade com chamadas antigas do fechamento de turno
    public void ExecutarSqlComCallback(
        string sql,
        ContextoExecucaoRotina ctx,
        Action<List<Dictionary<string, object?>>> aoSucesso,
        Action<Exception>? aoErro = null)
    {
        try
        {
            var dados = ExecutarSqlBruto(sql, ctx);
            if (aoSucesso != null)
            {
                aoSucesso(dados);
            }
        }
        catch (Exception ex)
        {
            UltimoErroSilenciado = ex.Message;
            if (aoErro != null)
            {
                aoErro(ex);
            }
            else if (!EstadoGlobalCrDigital.SilenciarErrosSecundarios)
            {
                throw;
            }
        }
    }

    // =========================================================================
    // ROTA 1: GET /api/reunioes
    // =========================================================================
    public Dictionary<string, object?> ExecutarListagemReunioesComConsolidacao(
        string? plantaIdParam,
        string? nivelParam,
        string? turnoParam,
        ContextoExecucaoRotina ctx,
        MotorIndicadoresLegado motorIndicadores,
        ProcessadorOcorrenciasRotina processadorOcorrencias,
        out int statusCode)
    {
        statusCode = 200;
        var respostaFinal = new Dictionary<string, object?>();
        var itens = new List<Dictionary<string, object?>>();

        try
        {
            // Validacao manual de parametros de entrada
            if (!string.IsNullOrWhiteSpace(plantaIdParam))
            {
                if (!Regex.IsMatch(plantaIdParam.Trim(), "^[0-9]+$"))
                {
                    statusCode = 400;
                    return new Dictionary<string, object?>
                    {
                        ["erro"] = "plantaId inválido",
                        ["valor_recebido"] = plantaIdParam
                    };
                }
            }

            if (!string.IsNullOrWhiteSpace(nivelParam))
            {
                var nivelLimpo = nivelParam.Trim().ToUpperInvariant();
                if (!Regex.IsMatch(nivelLimpo, "^N[1-5]$"))
                {
                    statusCode = 400;
                    return new Dictionary<string, object?>
                    {
                        ["erro"] = "nivel inválido",
                        ["valores_aceitos"] = new[] { "N1", "N2", "N3", "N4", "N5" }
                    };
                }
                nivelParam = nivelLimpo;
            }

            var sbSql = new StringBuilder();
            sbSql.Append("SELECT id, planta_id, nivel, data_reuniao, dia_semana, inicio, fim, status, campo_timer_segundos, resumo_texto ");
            sbSql.Append("FROM reuniao WHERE 1=1");

            if (!string.IsNullOrWhiteSpace(plantaIdParam))
            {
                sbSql.Append(" AND planta_id = " + plantaIdParam.Trim());
                if (int.TryParse(plantaIdParam.Trim(), out var pidGlobal))
                {
                    EstadoGlobalCrDigital.UltimaPlantaConsultadaId = pidGlobal;
                }
            }

            if (!string.IsNullOrWhiteSpace(nivelParam))
            {
                sbSql.Append(" AND nivel = '" + nivelParam.Trim() + "'");
            }

            // Filtro opcional de turno herdado do modulo de rotina anterior
            if (!string.IsNullOrWhiteSpace(turnoParam))
            {
                var tUpper = turnoParam.Trim().ToUpperInvariant();
                if (tUpper == "A" || tUpper == "MANHA")
                {
                    sbSql.Append(" AND EXTRACT(HOUR FROM inicio) >= 6 AND EXTRACT(HOUR FROM inicio) < 14");
                }
                else if (tUpper == "B" || tUpper == "TARDE")
                {
                    sbSql.Append(" AND EXTRACT(HOUR FROM inicio) >= 14 AND EXTRACT(HOUR FROM inicio) < 22");
                }
                else if (tUpper == "C" || tUpper == "NOITE")
                {
                    sbSql.Append(" AND (EXTRACT(HOUR FROM inicio) >= 22 OR EXTRACT(HOUR FROM inicio) < 6)");
                }
            }

            sbSql.Append(" ORDER BY id ASC LIMIT " + EstadoGlobalCrDigital.LimitePadraoReunioes);

            var reunioesRows = ExecutarSqlBruto(sbSql.ToString(), ctx);

            for (var i = 0; i < reunioesRows.Count; i++)
            {
                var r = reunioesRows[i];
                var reuniaoId = ConverterLong(r, "id");
                var plantaId = ConverterInt(r, "planta_id");
                var nivel = ConverterTexto(r, "nivel") ?? "N1";
                var dataReuniao = FormatarDataSql(r, "data_reuniao");
                var diaSemana = ConverterTexto(r, "dia_semana") ?? "";
                var inicioStr = FormatarTimestampSql(r, "inicio");
                var fimStr = FormatarTimestampSql(r, "fim");
                var statusReuniao = ConverterTexto(r, "status") ?? "ABERTA";
                var timerSegundos = ConverterInt(r, "campo_timer_segundos");
                var resumoTexto = ConverterTexto(r, "resumo_texto") ?? "";

                UltimoIdReuniaoProcessado = reuniaoId;

                try
                {
                    lock (EstadoGlobalCrDigital.TravaGlobal)
                    {
                        MapaUltimoStatusReuniao[reuniaoId] = statusReuniao;
                        if (ContagemReunioesPorNivel.ContainsKey(nivel))
                        {
                            ContagemReunioesPorNivel[nivel] = ContagemReunioesPorNivel[nivel] + 1;
                        }
                        else
                        {
                            ContagemReunioesPorNivel[nivel] = 1;
                        }
                    }
                }
                catch
                {
                }

                string? plantaNomeFormatado = null;
                string? plantaCodigo = null;

                // Consulta separada de planta para cada reuniao da pagina
                ExecutarSqlComCallback(
                    "SELECT id, nome, codigo, ativa FROM planta WHERE id = " + plantaId,
                    ctx,
                    plantaRows =>
                    {
                        if (plantaRows != null && plantaRows.Count > 0)
                        {
                            var nomeP = ConverterTexto(plantaRows[0], "nome") ?? "Planta";
                            var codP = ConverterTexto(plantaRows[0], "codigo") ?? "N/A";
                            plantaCodigo = codP;
                            plantaNomeFormatado = nomeP + " (" + codP + ")";

                            try
                            {
                                lock (EstadoGlobalCrDigital.TravaGlobal)
                                {
                                    EstadoGlobalCrDigital.CacheNomesPlanta[plantaId] = plantaNomeFormatado;
                                }
                            }
                            catch
                            {
                            }
                        }
                        else
                        {
                            _usouFallbackPlanta = true;
                            plantaNomeFormatado = "Unidade #" + plantaId;
                        }
                    });

                var totalParticipantes = 0;
                var totalPresentes = 0;
                var totalLideresPresentes = 0;

                // Consulta separada de presenca para cada reuniao
                var presRows = ExecutarSqlBruto(
                    "SELECT pessoa_id, presente, papel FROM reuniao_usuario WHERE reuniao_id = " + reuniaoId,
                    ctx);

                for (var j = 0; j < presRows.Count; j++)
                {
                    totalParticipantes++;
                    var presente = ConverterBool(presRows[j], "presente");
                    var papel = ConverterTexto(presRows[j], "papel") ?? "";

                    if (presente)
                    {
                        totalPresentes++;
                        if (!string.IsNullOrWhiteSpace(papel))
                        {
                            var papelUpper = papel.ToUpperInvariant();
                            if (papelUpper.Contains("LIDER") || papelUpper.Contains("COORD") || papelUpper.Contains("FACILIT"))
                            {
                                totalLideresPresentes++;
                            }
                        }
                    }
                }

                // Consulta separada de PIAPs da reuniao + contabilizacao cruzada no processador de ocorrencias
                var totalPiaps = 0;
                var totalTop3 = 0;
                var piapRows = ExecutarSqlBruto(
                    "SELECT id, top3, status FROM piap WHERE reuniao_id = " + reuniaoId,
                    ctx);

                for (var pIdx = 0; pIdx < piapRows.Count; pIdx++)
                {
                    totalPiaps++;
                    if (ConverterBool(piapRows[pIdx], "top3"))
                    {
                        totalTop3++;
                    }
                }

                // Consulta separada de planos de acao da reuniao
                var totalPlanosAbertos = 0;
                var totalPlanosVermelhos = 0;
                var planoRows = ExecutarSqlBruto(
                    "SELECT id, concluido, status, semaforo FROM plano_acao WHERE reuniao_id = " + reuniaoId,
                    ctx);

                for (var k = 0; k < planoRows.Count; k++)
                {
                    var concluido = ConverterBool(planoRows[k], "concluido");
                    var stPlano = (ConverterTexto(planoRows[k], "status") ?? "").ToUpperInvariant();
                    var semPlano = (ConverterTexto(planoRows[k], "semaforo") ?? "").ToUpperInvariant();

                    if (!concluido)
                    {
                        if (stPlano != "CONCLUIDO" && stPlano != "CANCELADO")
                        {
                            totalPlanosAbertos++;
                            if (semPlano == "VERMELHO")
                            {
                                totalPlanosVermelhos++;
                            }
                        }
                    }
                }

                // Validacao adicional de pilares e registro cruzado nos outros modulos
                var tempoPilaresSoma = 0;
                try
                {
                    var pilaresReuniao = ExecutarSqlBruto(
                        "SELECT pilar_id, timer_segundos FROM reuniao_pilar WHERE reuniao_id = " + reuniaoId,
                        ctx);
                    for (var pl = 0; pl < pilaresReuniao.Count; pl++)
                    {
                        tempoPilaresSoma += ConverterInt(pilaresReuniao[pl], "timer_segundos");
                    }
                }
                catch (Exception exPilar)
                {
                    UltimoErroSilenciado = exPilar.Message;
                }

                // Classificacao interna de aderencia da rotina N1-N5 (regras herdadas)
                var metaTempoSegundos = ObterTempoEsperadoPorNivel(nivel);
                var statusTempo = "NO_PRAZO";
                if (timerSegundos > 0)
                {
                    if (timerSegundos > metaTempoSegundos + 300)
                    {
                        statusTempo = "ESTOURO_CRITICO";
                    }
                    else
                    {
                        if (timerSegundos > metaTempoSegundos)
                        {
                            statusTempo = "ACIMA_DO_PREVISTO";
                        }
                        else
                        {
                            if (timerSegundos < metaTempoSegundos / 3)
                            {
                                statusTempo = "MUITO_CURTA";
                            }
                            else
                            {
                                statusTempo = "NO_PRAZO";
                            }
                        }
                    }
                }

                motorIndicadores.RegistrarAtividadeReuniaoNaMemoria(
                    plantaId,
                    reuniaoId,
                    nivel,
                    statusTempo,
                    tempoPilaresSoma);

                processadorOcorrencias.AtualizarTermometroOcorrenciasReuniao(
                    reuniaoId,
                    plantaId,
                    totalPiaps,
                    totalTop3,
                    totalPlanosAbertos,
                    totalPlanosVermelhos);

                var item = new Dictionary<string, object?>
                {
                    ["id"] = reuniaoId,
                    ["planta_id"] = plantaId,
                    ["planta_nome"] = plantaNomeFormatado,
                    ["nivel"] = nivel,
                    ["data_reuniao"] = dataReuniao,
                    ["dia_semana"] = diaSemana,
                    ["inicio"] = inicioStr,
                    ["fim"] = fimStr,
                    ["status"] = statusReuniao,
                    ["campo_timer_segundos"] = timerSegundos,
                    ["resumo_texto"] = resumoTexto,
                    ["total_participantes"] = totalParticipantes,
                    ["total_presentes"] = totalPresentes,
                    ["total_piaps"] = totalPiaps,
                    ["total_planos_abertos"] = totalPlanosAbertos
                };

                if (EstadoGlobalCrDigital.ModoCompatibilidadeTurnoAntigo)
                {
                    // Metadado interno guardado em memoria para auditoria de lideranca
                    try
                    {
                        lock (EstadoGlobalCrDigital.TravaGlobal)
                        {
                            CacheUltimasConsultas["reuniao_" + reuniaoId] =
                                statusTempo + "|" + totalLideresPresentes + "|" + (plantaCodigo ?? "");
                        }
                    }
                    catch
                    {
                    }
                }

                itens.Add(item);
            }

            respostaFinal["total"] = itens.Count;
            respostaFinal["tempo_ms"] = ctx.TempoDecorridoMs();
            respostaFinal["consultas_sql"] = ctx.ConsultasSqlNestaRequisicao;
            respostaFinal["itens"] = itens;

            RegistrarLogConsolidacao(
                "LISTA_REUNIOES total=" + itens.Count +
                " sql=" + ctx.ConsultasSqlNestaRequisicao +
                " ms=" + ctx.TempoDecorridoMs());

            return respostaFinal;
        }
        catch (Exception ex)
        {
            statusCode = 500;
            UltimoErroSilenciado = ex.Message;
            return new Dictionary<string, object?>
            {
                ["erro"] = "Erro ao listar reuniões",
                ["detalhe"] = ex.Message
            };
        }
    }

    // =========================================================================
    // ROTA 5: GET /api/reunioes/{id}/resumo
    // =========================================================================
    public Dictionary<string, object?> ExecutarMontagemResumoCompletoReuniao(
        string reuniaoIdTexto,
        ContextoExecucaoRotina ctx,
        MotorIndicadoresLegado motorIndicadores,
        ProcessadorOcorrenciasRotina processadorOcorrencias,
        out int statusCode)
    {
        statusCode = 200;

        if (string.IsNullOrWhiteSpace(reuniaoIdTexto) || !Regex.IsMatch(reuniaoIdTexto.Trim(), "^[0-9]+$"))
        {
            statusCode = 400;
            return new Dictionary<string, object?>
            {
                ["erro"] = "ID de reunião inválido"
            };
        }

        var idLimpo = reuniaoIdTexto.Trim();

        try
        {
            var rRows = ExecutarSqlBruto(
                "SELECT id, planta_id, nivel, data_reuniao, dia_semana, inicio, fim, status, campo_timer_segundos, resumo_texto " +
                "FROM reuniao WHERE id = " + idLimpo,
                ctx);

            if (rRows.Count == 0)
            {
                statusCode = 404;
                return new Dictionary<string, object?>
                {
                    ["erro"] = "Reunião não encontrada"
                };
            }

            var r = rRows[0];
            var reuniaoId = ConverterLong(r, "id");
            var plantaId = ConverterInt(r, "planta_id");
            var nivelReuniao = ConverterTexto(r, "nivel") ?? "N1";
            var dataReuniaoStr = FormatarDataSql(r, "data_reuniao");
            var diaSemanaStr = ConverterTexto(r, "dia_semana") ?? "";
            var inicioStr = FormatarTimestampSql(r, "inicio");
            var fimStr = FormatarTimestampSql(r, "fim");
            var statusReuniao = ConverterTexto(r, "status") ?? "";
            var timerReuniao = ConverterInt(r, "campo_timer_segundos");
            var resumoTexto = ConverterTexto(r, "resumo_texto") ?? "";

            EstadoGlobalCrDigital.UltimaPlantaConsultadaId = plantaId;
            UltimoIdReuniaoProcessado = reuniaoId;

            // Busca planta em consulta separada
            Dictionary<string, object?>? plantaObj = null;
            var plantaRows = ExecutarSqlBruto("SELECT nome, codigo, ativa FROM planta WHERE id = " + plantaId, ctx);
            if (plantaRows.Count > 0)
            {
                plantaObj = new Dictionary<string, object?>
                {
                    ["nome"] = ConverterTexto(plantaRows[0], "nome"),
                    ["codigo"] = ConverterTexto(plantaRows[0], "codigo")
                };
            }

            var reuniaoDict = new Dictionary<string, object?>
            {
                ["id"] = reuniaoId,
                ["planta_id"] = plantaId,
                ["planta"] = plantaObj,
                ["nivel"] = nivelReuniao,
                ["data_reuniao"] = dataReuniaoStr,
                ["dia_semana"] = diaSemanaStr,
                ["inicio"] = inicioStr,
                ["fim"] = fimStr,
                ["status"] = statusReuniao,
                ["campo_timer_segundos"] = timerReuniao,
                ["resumo_texto"] = resumoTexto
            };

            // -----------------------------------------------------------------
            // BLOCO 1: PARTICIPANTES E PRESENCA (consulta pessoa em loop)
            // -----------------------------------------------------------------
            var presRows = ExecutarSqlBruto(
                "SELECT pessoa_id, presente, papel FROM reuniao_usuario WHERE reuniao_id = " + idLimpo,
                ctx);

            var participantes = new List<Dictionary<string, object?>>();
            var qtdPresentesResumo = 0;
            var qtdAusentesResumo = 0;

            for (var i = 0; i < presRows.Count; i++)
            {
                var pessoaId = ConverterInt(presRows[i], "pessoa_id");
                var presente = ConverterBool(presRows[i], "presente");
                var papel = ConverterTexto(presRows[i], "papel") ?? "PARTICIPANTE";

                if (presente)
                {
                    qtdPresentesResumo++;
                }
                else
                {
                    qtdAusentesResumo++;
                }

                string nomePessoa = "Desconhecido";
                string? emailPessoa = null;
                string? cargoPessoa = null;

                try
                {
                    var pRows = ExecutarSqlBruto(
                        "SELECT id, nome, email, cargo, planta_id FROM pessoa WHERE id = " + pessoaId,
                        ctx);
                    if (pRows.Count > 0)
                    {
                        nomePessoa = ConverterTexto(pRows[0], "nome") ?? "Desconhecido";
                        emailPessoa = ConverterTexto(pRows[0], "email");
                        cargoPessoa = ConverterTexto(pRows[0], "cargo");

                        lock (EstadoGlobalCrDigital.TravaGlobal)
                        {
                            EstadoGlobalCrDigital.CachePessoasRecentes[pessoaId] = new Dictionary<string, object?>
                            {
                                ["nome"] = nomePessoa,
                                ["cargo"] = cargoPessoa,
                                ["email"] = emailPessoa
                            };
                        }
                    }
                }
                catch (Exception exPessoa)
                {
                    UltimoErroSilenciado = exPessoa.Message;
                }

                participantes.Add(new Dictionary<string, object?>
                {
                    ["pessoa_id"] = pessoaId,
                    ["nome"] = nomePessoa,
                    ["email"] = emailPessoa,
                    ["cargo"] = cargoPessoa,
                    ["presente"] = presente,
                    ["papel"] = papel
                });
            }

            // -----------------------------------------------------------------
            // BLOCO 2: PILARES E CRONOMETRO (consulta pilar em loop)
            // -----------------------------------------------------------------
            var pilaresRows = ExecutarSqlBruto(
                "SELECT pilar_id, timer_segundos, observacao FROM reuniao_pilar WHERE reuniao_id = " + idLimpo,
                ctx);

            var pilares = new List<Dictionary<string, object?>>();
            var tempoTotalPilares = 0;
            var pilarMaisDemorado = "";
            var maiorTempoPilar = -1;

            for (var i = 0; i < pilaresRows.Count; i++)
            {
                var pilarId = ConverterInt(pilaresRows[i], "pilar_id");
                var seg = ConverterInt(pilaresRows[i], "timer_segundos");
                var obs = ConverterTexto(pilaresRows[i], "observacao") ?? "";
                tempoTotalPilares += seg;

                var descricaoPilar = "Pilar";
                var ordemPilar = 0;

                var pDef = ExecutarSqlBruto(
                    "SELECT descricao, ordem FROM pilar WHERE id = " + pilarId,
                    ctx);

                if (pDef.Count > 0)
                {
                    descricaoPilar = ConverterTexto(pDef[0], "descricao") ?? "Pilar";
                    ordemPilar = ConverterInt(pDef[0], "ordem");
                }

                if (seg > maiorTempoPilar)
                {
                    maiorTempoPilar = seg;
                    pilarMaisDemorado = descricaoPilar;
                }

                pilares.Add(new Dictionary<string, object?>
                {
                    ["pilar_id"] = pilarId,
                    ["descricao"] = descricaoPilar,
                    ["ordem"] = ordemPilar,
                    ["timer_segundos"] = seg,
                    ["observacao"] = obs
                });
            }

            // -----------------------------------------------------------------
            // BLOCO 3: INDICADORES DA REUNIAO (consulta definicao e meta em loop)
            // -----------------------------------------------------------------
            var indRows = ExecutarSqlBruto(
                "SELECT id, indicador_id, periodo, real, acumulado, override_valor, origem, payload " +
                "FROM indicador_valor WHERE reuniao_id = " + idLimpo,
                ctx);

            var indicadores = new List<Dictionary<string, object?>>();

            for (var i = 0; i < indRows.Count; i++)
            {
                var iv = indRows[i];
                var medicaoId = ConverterLong(iv, "id");
                var indId = ConverterInt(iv, "indicador_id");
                var periodoStr = FormatarDataSql(iv, "periodo");
                var valorReal = ConverterDoubleLegado(iv, "real");
                var valorAcumulado = ConverterDoubleLegado(iv, "acumulado");
                var overrideTexto = ConverterTexto(iv, "override_valor");
                var origemTexto = ConverterTexto(iv, "origem") ?? "SISTEMA";

                double? overrideValorNum = null;
                if (!string.IsNullOrWhiteSpace(overrideTexto))
                {
                    if (TentarConverterNumeroComVirgulaOuPonto(overrideTexto, out var ovParsed))
                    {
                        overrideValorNum = ovParsed;
                    }
                }

                var valorEfetivo = overrideValorNum.HasValue ? overrideValorNum.Value : valorReal;

                var iDef = ExecutarSqlBruto(
                    "SELECT nome, unidade, meta, limite_verde, limite_amarelo FROM indicador WHERE id = " + indId,
                    ctx);

                var nomeKpi = "KPI";
                var unidadeKpi = "%";
                var cor = "VERDE";

                if (iDef.Count > 0)
                {
                    nomeKpi = ConverterTexto(iDef[0], "nome") ?? "KPI";
                    unidadeKpi = ConverterTexto(iDef[0], "unidade") ?? "%";
                    var limiteVerde = ConverterDoubleLegado(iDef[0], "limite_verde");
                    var limiteAmarelo = ConverterDoubleLegado(iDef[0], "limite_amarelo");

                    // Classificacao de semaforo para resumo de reuniao (ajuste turno B)
                    if (nomeKpi == "OEE")
                    {
                        if (valorEfetivo < limiteAmarelo)
                        {
                            if (valorEfetivo >= limiteVerde)
                            {
                                cor = "AMARELO";
                            }
                            else
                            {
                                cor = "VERMELHO";
                            }
                        }
                    }
                    else
                    {
                        if (valorEfetivo > limiteVerde)
                        {
                            if (valorEfetivo <= limiteAmarelo)
                            {
                                cor = "AMARELO";
                            }
                            else
                            {
                                cor = "VERMELHO";
                            }
                        }
                    }
                }

                // Consulta auxiliar de meta do dia para registro interno de aderencia
                try
                {
                    if (!string.IsNullOrWhiteSpace(periodoStr))
                    {
                        var metasAux = ExecutarSqlBruto(
                            "SELECT valor, tipo_periodo FROM meta_indicador WHERE planta_id = " + plantaId +
                            " AND indicador_id = " + indId +
                            " AND periodo = '" + periodoStr + "' LIMIT 1",
                            ctx);
                        if (metasAux.Count > 0)
                        {
                            motorIndicadores.AcumularReferenciaMetaMemoria(
                                plantaId,
                                indId,
                                periodoStr,
                                ConverterTexto(metasAux[0], "valor"),
                                valorEfetivo);
                        }
                    }
                }
                catch (Exception exMeta)
                {
                    UltimoErroSilenciado = exMeta.Message;
                }

                indicadores.Add(new Dictionary<string, object?>
                {
                    ["id"] = medicaoId,
                    ["indicador_id"] = indId,
                    ["nome"] = nomeKpi,
                    ["unidade"] = unidadeKpi,
                    ["periodo"] = periodoStr,
                    ["real"] = valorReal,
                    ["acumulado"] = valorAcumulado,
                    ["override_valor"] = overrideValorNum,
                    ["valor_efetivo"] = valorEfetivo,
                    ["origem"] = origemTexto,
                    ["semaforo"] = cor
                });
            }

            // -----------------------------------------------------------------
            // BLOCO 4: PLANOS DE ACAO DA REUNIAO (dono + comentarios em loop)
            // -----------------------------------------------------------------
            var acoesRows = ExecutarSqlBruto(
                "SELECT id, dono_id, descricao, prazo, status, semaforo, concluido " +
                "FROM plano_acao WHERE reuniao_id = " + idLimpo,
                ctx);

            var planosAcao = new List<Dictionary<string, object?>>();

            for (var i = 0; i < acoesRows.Count; i++)
            {
                var a = acoesRows[i];
                var planoId = ConverterLong(a, "id");
                var donoId = ConverterInt(a, "dono_id");
                var descricaoPlano = ConverterTexto(a, "descricao") ?? "";
                var prazoPlano = FormatarDataSql(a, "prazo");
                var statusPlano = ConverterTexto(a, "status") ?? "";
                var semaforoPlano = ConverterTexto(a, "semaforo") ?? "";
                var concluidoPlano = ConverterBool(a, "concluido");

                Dictionary<string, object?>? donoObj = null;
                var donoRows = ExecutarSqlBruto(
                    "SELECT nome, cargo FROM pessoa WHERE id = " + donoId,
                    ctx);
                if (donoRows.Count > 0)
                {
                    donoObj = new Dictionary<string, object?>
                    {
                        ["id"] = donoId,
                        ["nome"] = ConverterTexto(donoRows[0], "nome"),
                        ["cargo"] = ConverterTexto(donoRows[0], "cargo")
                    };
                }

                var comAcaoRows = ExecutarSqlBruto(
                    "SELECT id, pessoa_id, texto, criado_em FROM comentario " +
                    "WHERE entidade_tipo = 'PLANO' AND entidade_id = " + planoId,
                    ctx);

                var comentariosPlano = new List<Dictionary<string, object?>>();
                for (var cIdx = 0; cIdx < comAcaoRows.Count; cIdx++)
                {
                    comentariosPlano.Add(new Dictionary<string, object?>
                    {
                        ["texto"] = ConverterTexto(comAcaoRows[cIdx], "texto"),
                        ["criado_em"] = FormatarTimestampSql(comAcaoRows[cIdx], "criado_em")
                    });
                }

                planosAcao.Add(new Dictionary<string, object?>
                {
                    ["id"] = planoId,
                    ["dono"] = donoObj,
                    ["descricao"] = descricaoPlano,
                    ["prazo"] = prazoPlano,
                    ["status"] = statusPlano,
                    ["semaforo"] = semaforoPlano,
                    ["concluido"] = concluidoPlano,
                    ["comentarios"] = comentariosPlano
                });
            }

            // -----------------------------------------------------------------
            // BLOCO 5: PIAPS DA REUNIAO (escalonamentos em loop via processador)
            // -----------------------------------------------------------------
            var piapsRows = ExecutarSqlBruto(
                "SELECT id, criado_por, problema, impacto, acao_imediata, top3, go_and_see, suporte_solicitado, status, criado_em " +
                "FROM piap WHERE reuniao_id = " + idLimpo,
                ctx);

            var piaps = new List<Dictionary<string, object?>>();

            for (var i = 0; i < piapsRows.Count; i++)
            {
                var p = piapsRows[i];
                var piapId = ConverterLong(p, "id");
                var criadoPorId = ConverterInt(p, "criado_por");

                var escalonamentosPiap = processadorOcorrencias.BuscarEscalonamentosPorPiap(piapId, ctx, this);

                piaps.Add(new Dictionary<string, object?>
                {
                    ["id"] = piapId,
                    ["criado_por_id"] = criadoPorId,
                    ["problema"] = ConverterTexto(p, "problema"),
                    ["impacto"] = ConverterTexto(p, "impacto"),
                    ["acao_imediata"] = ConverterTexto(p, "acao_imediata"),
                    ["top3"] = ConverterBool(p, "top3"),
                    ["go_and_see"] = ConverterBool(p, "go_and_see"),
                    ["suporte_solicitado"] = ConverterBool(p, "suporte_solicitado"),
                    ["status"] = ConverterTexto(p, "status"),
                    ["criado_em"] = FormatarTimestampSql(p, "criado_em"),
                    ["escalonamentos"] = escalonamentosPiap
                });
            }

            // -----------------------------------------------------------------
            // BLOCO 6: COMENTARIOS DA REUNIAO (autor em loop)
            // -----------------------------------------------------------------
            var comReuniaoRows = ExecutarSqlBruto(
                "SELECT id, pessoa_id, texto, criado_em FROM comentario " +
                "WHERE entidade_tipo = 'REUNIAO' AND entidade_id = " + idLimpo,
                ctx);

            var comentariosReuniao = new List<Dictionary<string, object?>>();

            for (var i = 0; i < comReuniaoRows.Count; i++)
            {
                var comRow = comReuniaoRows[i];
                var autorId = ConverterInt(comRow, "pessoa_id");
                var nomeAutor = "N/A";

                try
                {
                    var autorRows = ExecutarSqlBruto("SELECT nome FROM pessoa WHERE id = " + autorId, ctx);
                    if (autorRows.Count > 0)
                    {
                        nomeAutor = ConverterTexto(autorRows[0], "nome") ?? "N/A";
                    }
                }
                catch
                {
                }

                comentariosReuniao.Add(new Dictionary<string, object?>
                {
                    ["id"] = ConverterLong(comRow, "id"),
                    ["autor"] = nomeAutor,
                    ["texto"] = ConverterTexto(comRow, "texto"),
                    ["criado_em"] = FormatarTimestampSql(comRow, "criado_em")
                });
            }

            // Registro final em memoria da sintese de reuniao
            RegistrarLogConsolidacao(
                "RESUMO_REUNIAO id=" + reuniaoId +
                " presentes=" + qtdPresentesResumo + "/" + (qtdPresentesResumo + qtdAusentesResumo) +
                " pilar_pico=" + pilarMaisDemorado +
                " sql=" + ctx.ConsultasSqlNestaRequisicao);

            return new Dictionary<string, object?>
            {
                ["tempo_ms"] = ctx.TempoDecorridoMs(),
                ["consultas_sql"] = ctx.ConsultasSqlNestaRequisicao,
                ["reuniao"] = reuniaoDict,
                ["tempo_total_pilares_segundos"] = tempoTotalPilares,
                ["participantes"] = participantes,
                ["pilares"] = pilares,
                ["indicadores"] = indicadores,
                ["planos_acao"] = planosAcao,
                ["piaps"] = piaps,
                ["comentarios"] = comentariosReuniao
            };
        }
        catch (Exception ex)
        {
            statusCode = 500;
            UltimoErroSilenciado = ex.Message;
            return new Dictionary<string, object?>
            {
                ["erro"] = "Erro ao montar resumo da reunião",
                ["detalhe"] = ex.Message
            };
        }
    }

    // =========================================================================
    // ROTINAS DE APOIO OPERACIONAL, REGRAS DE NIVEL E CONVERSOES INTERNAS
    // =========================================================================

    public int ObterTempoEsperadoPorNivel(string nivel)
    {
        if (string.IsNullOrWhiteSpace(nivel))
        {
            return 900;
        }
        var n = nivel.Trim().ToUpperInvariant();
        if (n == "N1")
        {
            return 600;
        }
        else
        {
            if (n == "N2")
            {
                return 900;
            }
            else
            {
                if (n == "N3")
                {
                    return 1200;
                }
                else
                {
                    if (n == "N4")
                    {
                        return 1800;
                    }
                    else
                    {
                        if (n == "N5")
                        {
                            return 2400;
                        }
                    }
                }
            }
        }
        return 900;
    }

    public string ClassificarNivelHierarquico(string nivelOrigem, string nivelDestino)
    {
        var ordOrigem = ConverterNivelParaOrdem(nivelOrigem);
        var ordDestino = ConverterNivelParaOrdem(nivelDestino);

        if (ordOrigem <= 0 || ordDestino <= 0)
        {
            return "INDEFINIDO";
        }

        if (ordDestino > ordOrigem)
        {
            var salto = ordDestino - ordOrigem;
            if (salto == 1)
            {
                return "ESCALONAMENTO_DIRETO";
            }
            else
            {
                if (salto == 2)
                {
                    return "ESCALONAMENTO_ACELERADO";
                }
                else
                {
                    return "ESCALONAMENTO_EMERGENCIAL";
                }
            }
        }
        else
        {
            if (ordDestino == ordOrigem)
            {
                return "REABERTURA_MESMO_NIVEL";
            }
            else
            {
                return "DEVOLUCAO_NIVEL_INFERIOR";
            }
        }
    }

    public int ConverterNivelParaOrdem(string? nivel)
    {
        if (string.IsNullOrWhiteSpace(nivel))
        {
            return 0;
        }
        var limpo = nivel.Trim().ToUpperInvariant();
        if (limpo == "N1") return 1;
        if (limpo == "N2") return 2;
        if (limpo == "N3") return 3;
        if (limpo == "N4") return 4;
        if (limpo == "N5") return 5;
        return 0;
    }

    public string ObterDescricaoNivelOperacional(string? nivel)
    {
        var ord = ConverterNivelParaOrdem(nivel);
        if (ord == 1) return "N1 - Operacao de Turno e Linha";
        if (ord == 2) return "N2 - Supervisao de Area";
        if (ord == 3) return "N3 - Coordenacao de Processo";
        if (ord == 4) return "N4 - Gerencia de Planta";
        if (ord == 5) return "N5 - Diretoria Industrial";
        return "Nivel nao mapeado";
    }

    // Validacao auxiliar de calendario operacional usada na consolidacao de reuniões e dashboards
    public bool EhDiaUtilIndustrial(string? diaSemanaTexto)
    {
        if (string.IsNullOrWhiteSpace(diaSemanaTexto))
        {
            return true;
        }
        var d = diaSemanaTexto.Trim().ToUpperInvariant();
        if (d.Contains("SAB") || d.Contains("DOM"))
        {
            return false;
        }
        return true;
    }

    public Dictionary<string, object?> BuscarDadosBasicosPlanta(int plantaId, ContextoExecucaoRotina ctx)
    {
        var saida = new Dictionary<string, object?>();
        var rows = ExecutarSqlBruto(
            "SELECT id, nome, codigo, ativa FROM planta WHERE id = " + plantaId,
            ctx);

        if (rows.Count > 0)
        {
            saida["id"] = ConverterInt(rows[0], "id");
            saida["nome"] = ConverterTexto(rows[0], "nome");
            saida["codigo"] = ConverterTexto(rows[0], "codigo");
            saida["ativa"] = ConverterBool(rows[0], "ativa");
        }

        return saida;
    }

    public Dictionary<string, object?>? BuscarPessoaSimples(int pessoaId, ContextoExecucaoRotina ctx)
    {
        if (pessoaId <= 0)
        {
            return null;
        }

        var rows = ExecutarSqlBruto(
            "SELECT id, nome, email, cargo, planta_id FROM pessoa WHERE id = " + pessoaId,
            ctx);

        if (rows.Count == 0)
        {
            return null;
        }

        return new Dictionary<string, object?>
        {
            ["id"] = ConverterInt(rows[0], "id"),
            ["nome"] = ConverterTexto(rows[0], "nome"),
            ["email"] = ConverterTexto(rows[0], "email"),
            ["cargo"] = ConverterTexto(rows[0], "cargo"),
            ["planta_id"] = ConverterInt(rows[0], "planta_id")
        };
    }

    public string MontarResumoTextualRapidoReuniao(
        string nivel,
        int totalPresentes,
        int totalParticipantes,
        int totalPiaps,
        int totalPlanosAbertos)
    {
        var sb = new StringBuilder();
        sb.Append("Ritual ").Append(nivel);
        if (totalParticipantes > 0)
        {
            var pct = Math.Round((double)totalPresentes * 100.0 / totalParticipantes, 1);
            sb.Append(" | Quórum ").Append(totalPresentes).Append("/").Append(totalParticipantes);
            sb.Append(" (").Append(pct.ToString("0.0", CultureInfo.InvariantCulture)).Append("%)");
        }
        else
        {
            sb.Append(" | Sem lista de presença");
        }

        if (totalPiaps > 0)
        {
            sb.Append(" | PIAPS: ").Append(totalPiaps);
        }

        if (totalPlanosAbertos > 0)
        {
            sb.Append(" | Planos em aberto: ").Append(totalPlanosAbertos);
        }

        return sb.ToString();
    }

    // Conversores duplicados de versoes anteriores mantidos porque outros fluxos chamam ambos
    public static string? ConverterTexto(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return null;
        }
        return Convert.ToString(row[chave], CultureInfo.InvariantCulture);
    }

    public static int ConverterInt(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0;
        }
        var valor = row[chave];
        if (valor is int i) return i;
        if (valor is short s) return s;
        if (valor is long l) return (int)l;
        if (int.TryParse(Convert.ToString(valor, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    public static long ConverterLong(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0;
        }
        var valor = row[chave];
        if (valor is long l) return l;
        if (valor is int i) return i;
        if (long.TryParse(Convert.ToString(valor, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    public static bool ConverterBool(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return false;
        }
        var valor = row[chave];
        if (valor is bool b) return b;
        var txt = (Convert.ToString(valor, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
        if (txt == "t" || txt == "true" || txt == "1" || txt == "s" || txt == "sim")
        {
            return true;
        }
        return false;
    }

    public static double ConverterDoubleLegado(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0.0;
        }
        var valor = row[chave];
        if (valor is double d) return d;
        if (valor is float f) return f;
        if (valor is decimal dec) return (double)dec;
        if (valor is int i) return i;
        if (valor is long l) return l;

        var texto = Convert.ToString(valor, CultureInfo.InvariantCulture);
        if (TentarConverterNumeroComVirgulaOuPonto(texto, out var res))
        {
            return res;
        }
        return 0.0;
    }

    public static bool TentarConverterNumeroComVirgulaOuPonto(string? texto, out double resultado)
    {
        resultado = 0.0;
        if (string.IsNullOrWhiteSpace(texto))
        {
            return false;
        }
        var limpo = texto.Trim();
        if (double.TryParse(limpo, NumberStyles.Any, CultureInfo.InvariantCulture, out resultado))
        {
            return true;
        }
        var normalizado = limpo.Replace(",", ".");
        if (double.TryParse(normalizado, NumberStyles.Any, CultureInfo.InvariantCulture, out resultado))
        {
            return true;
        }
        return false;
    }

    public static string FormatarDataSql(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return "";
        }
        var v = row[chave];
        if (v is DateOnly dOnly)
        {
            return dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (v is DateTime dt)
        {
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        var txt = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        if (txt.Length >= 10)
        {
            return txt.Substring(0, 10);
        }
        return txt;
    }

    public static string FormatarTimestampSql(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return "";
        }
        var v = row[chave];
        if (v is DateTime dt)
        {
            return dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (v is DateTimeOffset dto)
        {
            return dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (v is DateOnly dOnly)
        {
            return dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
    }

    private void RegistrarLogConsolidacao(string linha)
    {
        try
        {
            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                if (LogsConsolidacaoTurno.Count > 300)
                {
                    LogsConsolidacaoTurno.RemoveRange(0, 100);
                }
                LogsConsolidacaoTurno.Add(
                    DateTime.UtcNow.ToString("HH:mm:ss") +
                    " [tentativas=" + _tentativasLeitura +
                    " fallback=" + _usouFallbackPlanta + "] " + linha);
            }
        }
        catch
        {
        }
    }
}
