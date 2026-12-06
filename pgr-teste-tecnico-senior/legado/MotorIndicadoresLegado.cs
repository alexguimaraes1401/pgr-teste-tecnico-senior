using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace CrDigitalLegado;

// Motor de consolidacao de indicadores industriais (Delay, Speed Loss, Waste e OEE)
// Concentra leitura de snapshots, metas por periodo, overrides de contingencia e regras de semaforo
public class MotorIndicadoresLegado
{
    public static Dictionary<string, double> UltimosValoresPorChave = new Dictionary<string, double>();
    public static Dictionary<int, string> UltimoStatusAtividadePlanta = new Dictionary<int, string>();
    public static Dictionary<string, string> UltimasReferenciasMeta = new Dictionary<string, string>();
    public static List<string> HistoricoAlertasKpi = new List<string>();
    public static int TotalCalculosSemaforoExecutados = 0;
    public static int TotalOverridesDetectados = 0;
    public static string UltimaFalhaJsonSnapshot = "";

    private string _connStr;
    private bool _flagRecalculoAtivo = true;

    // Lambdas auxiliares mantidas no campo de instancia por heranca da versao anterior
    private readonly Func<double, double, double> _calcVariacaoPercentual = (atual, referencia) =>
    {
        if (Math.Abs(referencia) < 0.00001)
        {
            return 0.0;
        }
        return Math.Round(((atual - referencia) / referencia) * 100.0, 2);
    };

    public MotorIndicadoresLegado()
    {
        _connStr = EstadoGlobalCrDigital.ConnectionStringAtual;
        if (string.IsNullOrWhiteSpace(_connStr))
        {
            EstadoGlobalCrDigital.InicializarConfiguracao();
            _connStr = EstadoGlobalCrDigital.ConnectionStringAtual;
        }
    }

    // Executor ADO.NET duplicado localmente neste modulo (abre conexao nova por consulta)
    private List<Dictionary<string, object?>> ConsultarBancoDireto(string sql, ContextoExecucaoRotina ctx)
    {
        ctx.IncrementarSql();
        var resultado = new List<Dictionary<string, object?>>();

        using var conn = new NpgsqlConnection(_connStr);
        conn.Open();
        using var cmd = new NpgsqlCommand(sql, conn);
        cmd.CommandTimeout = 30;
        using var rd = cmd.ExecuteReader();

        while (rd.Read())
        {
            var mapa = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < rd.FieldCount; i++)
            {
                mapa[rd.GetName(i)] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            }
            resultado.Add(mapa);
        }

        return resultado;
    }

    public void RegistrarAtividadeReuniaoNaMemoria(
        int plantaId,
        long reuniaoId,
        string nivel,
        string statusTempo,
        int tempoPilaresSegundos)
    {
        try
        {
            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                UltimoStatusAtividadePlanta[plantaId] =
                    "R#" + reuniaoId + ":" + nivel + ":" + statusTempo + ":" + tempoPilaresSegundos + "s";
            }
        }
        catch
        {
        }
    }

    public void AcumularReferenciaMetaMemoria(
        int plantaId,
        int indicadorId,
        string periodo,
        string? valorMetaTexto,
        double valorEfetivo)
    {
        try
        {
            var chave = plantaId + "_" + indicadorId + "_" + periodo;
            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                UltimasReferenciasMeta[chave] = (valorMetaTexto ?? "") + "|" + valorEfetivo.ToString("0.###", CultureInfo.InvariantCulture);
            }
        }
        catch
        {
        }
    }

    // =========================================================================
    // ROTA 2: GET /api/dashboard/{plantaId}
    // =========================================================================
    public Dictionary<string, object?> ExecutarDashboardCompletoPlanta(
        string plantaIdTexto,
        string? janelaDiasTexto,
        ContextoExecucaoRotina ctx,
        GerenciadorCrDigital gerenciador,
        ProcessadorOcorrenciasRotina processadorOcorrencias,
        out int statusCode)
    {
        statusCode = 200;

        if (string.IsNullOrWhiteSpace(plantaIdTexto) || !Regex.IsMatch(plantaIdTexto.Trim(), "^[0-9]+$"))
        {
            statusCode = 400;
            return new Dictionary<string, object?>
            {
                ["erro"] = "ID de planta inválido"
            };
        }

        var plantaIdLimpo = plantaIdTexto.Trim();
        var plantaIdNum = int.Parse(plantaIdLimpo, CultureInfo.InvariantCulture);
        EstadoGlobalCrDigital.UltimaPlantaConsultadaId = plantaIdNum;

        var limiteSnapshots = EstadoGlobalCrDigital.LimitePadraoSnapshots;
        if (!string.IsNullOrWhiteSpace(janelaDiasTexto))
        {
            if (int.TryParse(janelaDiasTexto.Trim(), out var diasParsed))
            {
                if (diasParsed >= 1 && diasParsed <= 30)
                {
                    limiteSnapshots = diasParsed;
                }
            }
        }

        try
        {
            // 1. Consulta planta
            var plantaRows = ConsultarBancoDireto(
                "SELECT id, nome, codigo, ativa FROM planta WHERE id = " + plantaIdLimpo,
                ctx);

            if (plantaRows.Count == 0)
            {
                statusCode = 404;
                return new Dictionary<string, object?>
                {
                    ["erro"] = "Planta não encontrada"
                };
            }

            var plantaNome = LerTexto(plantaRows[0], "nome") ?? "Planta";
            var plantaCodigo = LerTexto(plantaRows[0], "codigo") ?? "N/A";

            // 2. Consulta snapshots recentes da planta
            var snapsRows = ConsultarBancoDireto(
                "SELECT id, planta_id, periodo, delay, speed_loss, waste, oee, kpi_json, recalculado " +
                "FROM dashboard_snapshot WHERE planta_id = " + plantaIdLimpo +
                " ORDER BY periodo DESC, id DESC LIMIT " + limiteSnapshots,
                ctx);

            // 3. Consulta definicoes de indicadores
            var indicadoresDef = ConsultarBancoDireto(
                "SELECT id, nome, unidade, meta, limite_verde, limite_amarelo, ativo FROM indicador ORDER BY id ASC",
                ctx);

            var snapshotsEnriquecidos = new List<Dictionary<string, object?>>();
            var oeeAnteriorParaTendencia = -1.0;

            for (var i = 0; i < snapsRows.Count; i++)
            {
                var s = snapsRows[i];
                var snapId = LerLong(s, "id");
                var snapPlantaId = LerInt(s, "planta_id");
                var periodoStr = FormatarDataLocal(s, "periodo");
                var delayVal = LerDouble(s, "delay");
                var speedLossVal = LerDouble(s, "speed_loss");
                var wasteVal = LerDouble(s, "waste");
                var oeeVal = LerDouble(s, "oee");
                var kpiJsonRaw = LerTexto(s, "kpi_json");
                var recalculado = LerBool(s, "recalculado");

                // Parsing manual de JSONB com fallback silencioso
                var tendenciaStr = "ESTAVEL";
                if (!string.IsNullOrWhiteSpace(kpiJsonRaw))
                {
                    try
                    {
                        using var docJson = JsonDocument.Parse(kpiJsonRaw);
                        if (docJson.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            if (docJson.RootElement.TryGetProperty("tendencia", out var propTend))
                            {
                                var tVal = propTend.GetString();
                                if (!string.IsNullOrWhiteSpace(tVal))
                                {
                                    tendenciaStr = tVal;
                                }
                            }
                            else if (docJson.RootElement.TryGetProperty("trend", out var propTrendEn))
                            {
                                var tValEn = propTrendEn.GetString();
                                if (!string.IsNullOrWhiteSpace(tValEn))
                                {
                                    tendenciaStr = tValEn;
                                }
                            }
                        }
                    }
                    catch (Exception exJson)
                    {
                        UltimaFalhaJsonSnapshot = exJson.Message;
                        if (oeeAnteriorParaTendencia >= 0)
                        {
                            if (oeeVal > oeeAnteriorParaTendencia + 0.5)
                            {
                                tendenciaStr = "MELHORA";
                            }
                            else if (oeeVal < oeeAnteriorParaTendencia - 0.5)
                            {
                                tendenciaStr = "QUEDA";
                            }
                            else
                            {
                                tendenciaStr = "ESTAVEL";
                            }
                        }
                    }
                }

                oeeAnteriorParaTendencia = oeeVal;

                // Carrega medicoes do dia para este snapshot
                var medicoesDoDia = ConsultarBancoDireto(
                    "SELECT id, indicador_id, reuniao_id, real, acumulado, override_valor, origem, payload " +
                    "FROM indicador_valor WHERE planta_id = " + plantaIdLimpo +
                    " AND periodo = '" + periodoStr + "' LIMIT 8",
                    ctx);

                var kpisDetalhados = new List<Dictionary<string, object?>>();

                for (var m = 0; m < medicoesDoDia.Count; m++)
                {
                    var mv = medicoesDoDia[m];
                    var medicaoId = LerLong(mv, "id");
                    var indId = LerInt(mv, "indicador_id");
                    var realVal = LerDouble(mv, "real");
                    var acumuladoVal = LerDouble(mv, "acumulado");
                    var overrideRaw = LerTexto(mv, "override_valor");
                    var origemVal = LerTexto(mv, "origem") ?? "SISTEMA";
                    var payloadKpiRaw = LerTexto(mv, "payload");

                    // Busca linear na lista de definicoes carregada
                    Dictionary<string, object?>? defEncontrada = null;
                    for (var d = 0; d < indicadoresDef.Count; d++)
                    {
                        if (LerInt(indicadoresDef[d], "id") == indId)
                        {
                            defEncontrada = indicadoresDef[d];
                            break;
                        }
                    }

                    // Fallback redundante consultando tabela indicador se nao achou
                    if (defEncontrada == null)
                    {
                        var defExtra = ConsultarBancoDireto(
                            "SELECT id, nome, unidade, meta, limite_verde, limite_amarelo FROM indicador WHERE id = " + indId,
                            ctx);
                        if (defExtra.Count > 0)
                        {
                            defEncontrada = defExtra[0];
                        }
                    }

                    // Busca meta especifica para o periodo e indicador da medicao
                    var metaRows = ConsultarBancoDireto(
                        "SELECT valor, tipo_periodo FROM meta_indicador WHERE planta_id = " + plantaIdLimpo +
                        " AND indicador_id = " + indId +
                        " AND periodo = '" + periodoStr + "' LIMIT 1",
                        ctx);

                    double? overrideValorNum = null;
                    if (!string.IsNullOrWhiteSpace(overrideRaw))
                    {
                        if (ConverterTextoNumericoLocal(overrideRaw, out var ovNum))
                        {
                            overrideValorNum = ovNum;
                            Interlocked.Increment(ref TotalOverridesDetectados);
                        }
                    }

                    var valorEfetivo = overrideValorNum.HasValue ? overrideValorNum.Value : realVal;

                    var metaNum = 0.0;
                    var tipoPeriodo = "DIA";
                    if (metaRows.Count > 0)
                    {
                        var metaTxt = LerTexto(metaRows[0], "valor");
                        if (ConverterTextoNumericoLocal(metaTxt, out var metaParsed))
                        {
                            metaNum = metaParsed;
                        }
                        else if (defEncontrada != null)
                        {
                            metaNum = LerDouble(defEncontrada, "meta");
                        }

                        var tp = LerTexto(metaRows[0], "tipo_periodo");
                        if (!string.IsNullOrWhiteSpace(tp))
                        {
                            tipoPeriodo = tp;
                        }
                    }
                    else
                    {
                        if (defEncontrada != null)
                        {
                            metaNum = LerDouble(defEncontrada, "meta");
                        }
                    }

                    // Calculo do semaforo no dashboard (OEE: maior eh melhor; demais: menor eh melhor)
                    var nomeInd = defEncontrada != null ? (LerTexto(defEncontrada, "nome") ?? "Desconhecido") : "Desconhecido";
                    var unidadeInd = defEncontrada != null ? (LerTexto(defEncontrada, "unidade") ?? "%") : "%";
                    var semaforo = "VERDE";

                    if (defEncontrada != null)
                    {
                        var limVerde = LerDouble(defEncontrada, "limite_verde");
                        var limAmarelo = LerDouble(defEncontrada, "limite_amarelo");
                        semaforo = CalcularSemaforoDashboardComAuditoria(
                            nomeInd,
                            valorEfetivo,
                            limVerde,
                            limAmarelo,
                            plantaCodigo,
                            periodoStr,
                            payloadKpiRaw);
                    }

                    // Registro de ultima leitura em cache estatico global
                    try
                    {
                        var chaveMem = plantaIdLimpo + ":" + nomeInd + ":" + periodoStr;
                        lock (EstadoGlobalCrDigital.TravaGlobal)
                        {
                            UltimosValoresPorChave[chaveMem] = valorEfetivo;
                        }
                    }
                    catch
                    {
                    }

                    kpisDetalhados.Add(new Dictionary<string, object?>
                    {
                        ["medicao_id"] = medicaoId,
                        ["indicador_id"] = indId,
                        ["nome"] = nomeInd,
                        ["unidade"] = unidadeInd,
                        ["real"] = realVal,
                        ["acumulado"] = acumuladoVal,
                        ["override_valor"] = overrideValorNum,
                        ["valor_efetivo"] = valorEfetivo,
                        ["meta"] = metaNum,
                        ["tipo_periodo"] = tipoPeriodo,
                        ["origem"] = origemVal,
                        ["semaforo"] = semaforo
                    });
                }

                // Verificacao adicional de consistencia do snapshot com o processador de ocorrencias
                if (_flagRecalculoAtivo && i < 3)
                {
                    try
                    {
                        var qtdPiapsDia = processadorOcorrencias.ContarPiapsAbertosPlantaNoDia(
                            plantaIdNum,
                            periodoStr,
                            ctx,
                            gerenciador);
                        if (qtdPiapsDia > 0 && oeeVal < 75.0)
                        {
                            RegistrarAlertaKpi(
                                "CRITICO planta=" + plantaCodigo +
                                " periodo=" + periodoStr +
                                " oee=" + oeeVal.ToString("0.00", CultureInfo.InvariantCulture) +
                                " piaps_abertos=" + qtdPiapsDia);
                        }
                    }
                    catch
                    {
                    }
                }

                snapshotsEnriquecidos.Add(new Dictionary<string, object?>
                {
                    ["id"] = snapId,
                    ["planta_id"] = snapPlantaId,
                    ["periodo"] = periodoStr,
                    ["delay"] = delayVal,
                    ["speed_loss"] = speedLossVal,
                    ["waste"] = wasteVal,
                    ["oee"] = oeeVal,
                    ["tendencia"] = tendenciaStr,
                    ["recalculado"] = recalculado,
                    ["kpis"] = kpisDetalhados
                });
            }

            // Reavaliacao interna de desvio medio entre snapshots (usado para telemetria em memoria)
            ConsolidarDiagnosticoDesvioInterno(plantaCodigo, snapshotsEnriquecidos);

            return new Dictionary<string, object?>
            {
                ["planta"] = new Dictionary<string, object?>
                {
                    ["id"] = LerInt(plantaRows[0], "id"),
                    ["nome"] = plantaNome,
                    ["codigo"] = plantaCodigo
                },
                ["tempo_ms"] = ctx.TempoDecorridoMs(),
                ["consultas_sql"] = ctx.ConsultasSqlNestaRequisicao,
                ["snapshots"] = snapshotsEnriquecidos
            };
        }
        catch (Exception ex)
        {
            statusCode = 500;
            RegistrarAlertaKpi("ERRO_DASHBOARD planta=" + plantaIdLimpo + " => " + ex.Message);
            return new Dictionary<string, object?>
            {
                ["erro"] = "Erro ao carregar dashboard da planta",
                ["detalhe"] = ex.Message
            };
        }
    }

    // =========================================================================
    // REGRAS DE SEMAFORO, ACUMULADOS, CASCATEAMENTO E DESVIOS DOS 4 KPIS
    // =========================================================================

    private string CalcularSemaforoDashboardComAuditoria(
        string nomeInd,
        double valorEfetivo,
        double limVerde,
        double limAmarelo,
        string plantaCodigo,
        string periodoStr,
        string? payloadKpiRaw)
    {
        Interlocked.Increment(ref TotalCalculosSemaforoExecutados);
        var cor = "VERDE";

        if (nomeInd == "OEE")
        {
            if (valorEfetivo >= limVerde)
            {
                cor = "VERDE";
            }
            else
            {
                if (valorEfetivo >= limAmarelo)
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
            if (valorEfetivo <= limVerde)
            {
                cor = "VERDE";
            }
            else
            {
                if (valorEfetivo <= limAmarelo)
                {
                    cor = "AMARELO";
                }
                else
                {
                    cor = "VERMELHO";
                }
            }
        }

        // Auditoria de payload auxiliar quando houver contingencia ou reprocessamento
        if (!string.IsNullOrWhiteSpace(payloadKpiRaw))
        {
            try
            {
                if (payloadKpiRaw.Contains("reprocessado") || payloadKpiRaw.Contains("contingencia"))
                {
                    var desvio = _calcVariacaoPercentual(valorEfetivo, limVerde);
                    if (cor == "VERMELHO")
                    {
                        RegistrarAlertaKpi(
                            "DESVIO_VERMELHO " + plantaCodigo + " " + nomeInd +
                            " periodo=" + periodoStr +
                            " efetivo=" + valorEfetivo.ToString("0.00", CultureInfo.InvariantCulture) +
                            " desvio=" + desvio.ToString("0.00", CultureInfo.InvariantCulture) + "%");
                    }
                }
            }
            catch
            {
            }
        }

        return cor;
    }

    private void ConsolidarDiagnosticoDesvioInterno(
        string plantaCodigo,
        List<Dictionary<string, object?>> snapshots)
    {
        if (snapshots == null || snapshots.Count == 0)
        {
            return;
        }

        double somaOee = 0.0;
        double somaDelay = 0.0;
        double somaSpeed = 0.0;
        double somaWaste = 0.0;
        int qtdVermelhos = 0;
        int qtdAmarelos = 0;
        int qtdOverrides = 0;

        for (var i = 0; i < snapshots.Count; i++)
        {
            var snap = snapshots[i];
            somaOee += LerDouble(snap, "oee");
            somaDelay += LerDouble(snap, "delay");
            somaSpeed += LerDouble(snap, "speed_loss");
            somaWaste += LerDouble(snap, "waste");

            if (snap.ContainsKey("kpis") && snap["kpis"] is List<Dictionary<string, object?>> kpis)
            {
                for (var j = 0; j < kpis.Count; j++)
                {
                    var sem = LerTexto(kpis[j], "semaforo") ?? "";
                    if (sem == "VERMELHO")
                    {
                        qtdVermelhos++;
                    }
                    else if (sem == "AMARELO")
                    {
                        qtdAmarelos++;
                    }

                    if (kpis[j].ContainsKey("override_valor") && kpis[j]["override_valor"] != null)
                    {
                        qtdOverrides++;
                    }
                }
            }
        }

        var mediaOee = Math.Round(somaOee / snapshots.Count, 2);
        var mediaDelay = Math.Round(somaDelay / snapshots.Count, 2);
        var mediaSpeed = Math.Round(somaSpeed / snapshots.Count, 2);
        var mediaWaste = Math.Round(somaWaste / snapshots.Count, 2);

        var classificacaoGeral = AvaliarSaudeOperacionalPlanta(
            mediaOee,
            mediaDelay,
            mediaSpeed,
            mediaWaste,
            qtdVermelhos,
            qtdAmarelos,
            qtdOverrides);

        RegistrarAlertaKpi(
            "RESUMO_PLANTA " + plantaCodigo +
            " saude=" + classificacaoGeral +
            " oee_medio=" + mediaOee.ToString("0.00", CultureInfo.InvariantCulture) +
            " vermelhos=" + qtdVermelhos +
            " overrides=" + qtdOverrides);
    }

    public string AvaliarSaudeOperacionalPlanta(
        double mediaOee,
        double mediaDelay,
        double mediaSpeedLoss,
        double mediaWaste,
        int qtdVermelhos,
        int qtdAmarelos,
        int qtdOverrides)
    {
        var pontuacaoRisco = 0;

        if (mediaOee < 75.0)
        {
            pontuacaoRisco += 40;
        }
        else
        {
            if (mediaOee < 85.0)
            {
                pontuacaoRisco += 20;
            }
            else
            {
                if (mediaOee < 90.0)
                {
                    pontuacaoRisco += 5;
                }
            }
        }

        if (mediaDelay > 8.0)
        {
            pontuacaoRisco += 20;
        }
        else if (mediaDelay > 5.0)
        {
            pontuacaoRisco += 10;
        }

        if (mediaSpeedLoss > 6.0)
        {
            pontuacaoRisco += 15;
        }
        else if (mediaSpeedLoss > 3.5)
        {
            pontuacaoRisco += 7;
        }

        if (mediaWaste > 4.0)
        {
            pontuacaoRisco += 15;
        }
        else if (mediaWaste > 2.0)
        {
            pontuacaoRisco += 8;
        }

        if (qtdVermelhos >= 4)
        {
            pontuacaoRisco += 25;
        }
        else if (qtdVermelhos >= 2)
        {
            pontuacaoRisco += 12;
        }

        if (qtdAmarelos >= 6)
        {
            pontuacaoRisco += 10;
        }

        if (qtdOverrides >= 3)
        {
            pontuacaoRisco += 10;
        }

        if (pontuacaoRisco >= 60)
        {
            return "CRITICO_ESCALONAR_N4";
        }
        if (pontuacaoRisco >= 35)
        {
            return "ATENCAO_REVISAR_N3";
        }
        if (pontuacaoRisco >= 15)
        {
            return "OBSERVACAO_N2";
        }
        return "ESTAVEL_N1";
    }

    // Reprocessamento de faixas acumuladas (DIA / MES / TRIMESTRE / ANO) herdado do fechamento mensal
    public double CalcularAcumuladoPonderadoPeriodo(
        string tipoPeriodo,
        List<double> medicoesDiarias,
        double metaReferencia,
        bool ehIndicadorMaiorMelhor)
    {
        if (medicoesDiarias == null || medicoesDiarias.Count == 0)
        {
            return 0.0;
        }

        var tipo = (tipoPeriodo ?? "DIA").Trim().ToUpperInvariant();
        double soma = 0.0;
        double pesoTotal = 0.0;

        for (var i = 0; i < medicoesDiarias.Count; i++)
        {
            var valor = medicoesDiarias[i];
            var peso = 1.0;

            if (tipo == "MES")
            {
                // Dias mais recentes tinham peso maior na regra antiga de fechamento
                peso = i >= medicoesDiarias.Count - 5 ? 1.25 : 1.0;
            }
            else if (tipo == "TRIMESTRE")
            {
                peso = i >= medicoesDiarias.Count - 15 ? 1.15 : 1.0;
            }
            else if (tipo == "ANO")
            {
                peso = 1.0;
            }

            if (ehIndicadorMaiorMelhor)
            {
                if (valor < 0) valor = 0;
                if (valor > 100) valor = 100;
            }
            else
            {
                if (valor < 0) valor = 0;
            }

            soma += valor * peso;
            pesoTotal += peso;
        }

        if (pesoTotal <= 0)
        {
            return metaReferencia;
        }

        return Math.Round(soma / pesoTotal, 2);
    }

    public string DeterminarSinalTendenciaSerie(List<double> serieValores, bool maiorMelhor)
    {
        if (serieValores == null || serieValores.Count < 2)
        {
            return "ESTAVEL";
        }

        var primeiro = serieValores[0];
        var ultimo = serieValores[serieValores.Count - 1];
        var diferenca = ultimo - primeiro;

        if (Math.Abs(diferenca) < 0.35)
        {
            return "ESTAVEL";
        }

        if (maiorMelhor)
        {
            return diferenca > 0 ? "MELHORA" : "QUEDA";
        }
        else
        {
            return diferenca < 0 ? "MELHORA" : "QUEDA";
        }
    }

    // Conversores locais duplicados em relacao a GerenciadorCrDigital (mantidos por dependencia interna)
    private static string? LerTexto(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return null;
        }
        return Convert.ToString(row[chave], CultureInfo.InvariantCulture);
    }

    private static int LerInt(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0;
        }
        if (row[chave] is int i) return i;
        if (row[chave] is short s) return s;
        if (row[chave] is long l) return (int)l;
        if (int.TryParse(Convert.ToString(row[chave], CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static long LerLong(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0;
        }
        if (row[chave] is long l) return l;
        if (row[chave] is int i) return i;
        if (long.TryParse(Convert.ToString(row[chave], CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static bool LerBool(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return false;
        }
        if (row[chave] is bool b) return b;
        var s = (Convert.ToString(row[chave], CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
        return s == "t" || s == "true" || s == "1";
    }

    private static double LerDouble(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0.0;
        }
        var v = row[chave];
        if (v is double d) return d;
        if (v is float f) return f;
        if (v is decimal dec) return (double)dec;
        if (v is int i) return i;
        if (v is long l) return l;
        var txt = Convert.ToString(v, CultureInfo.InvariantCulture);
        if (ConverterTextoNumericoLocal(txt, out var parsed))
        {
            return parsed;
        }
        return 0.0;
    }

    private static bool ConverterTextoNumericoLocal(string? texto, out double valor)
    {
        valor = 0.0;
        if (string.IsNullOrWhiteSpace(texto))
        {
            return false;
        }
        var limpo = texto.Trim();
        if (double.TryParse(limpo, NumberStyles.Any, CultureInfo.InvariantCulture, out valor))
        {
            return true;
        }
        var ajustado = limpo.Replace(",", ".");
        return double.TryParse(ajustado, NumberStyles.Any, CultureInfo.InvariantCulture, out valor);
    }

    private static string FormatarDataLocal(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return "";
        }
        var v = row[chave];
        if (v is DateOnly d) return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (v is DateTime dt) return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var txt = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        return txt.Length >= 10 ? txt.Substring(0, 10) : txt;
    }

    private static void RegistrarAlertaKpi(string msg)
    {
        try
        {
            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                if (HistoricoAlertasKpi.Count > 400)
                {
                    HistoricoAlertasKpi.RemoveRange(0, 100);
                }
                HistoricoAlertasKpi.Add(DateTime.UtcNow.ToString("O") + " | " + msg);
            }
        }
        catch
        {
        }
    }
}
