using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace CrDigitalLegado;

// Processador operacional de PIAPS (captura de problemas), escalonamentos N1->N5 e comentarios
// Mantido em paralelo ao GerenciadorCrDigital desde a entrada das plantas Gama e Delta
public class ProcessadorOcorrenciasRotina
{
    public static Dictionary<long, string> TermometroReuniaoMemoria = new Dictionary<long, string>();
    public static Dictionary<long, int> ProfundidadeCadeiaEscalonamento = new Dictionary<long, int>();
    public static List<string> FilaTrilhaEscalonamentosMemoria = new List<string>();
    public static long TotalPiapsProcessados = 0;
    public static long TotalEscalonamentosRastreados = 0;
    public static string UltimoMotivoEscalonamento = "";

    private string _connStr;
    private int _contadorConsultasInterno = 0;

    public ProcessadorOcorrenciasRotina()
    {
        _connStr = EstadoGlobalCrDigital.ConnectionStringAtual;
        if (string.IsNullOrWhiteSpace(_connStr))
        {
            EstadoGlobalCrDigital.InicializarConfiguracao();
            _connStr = EstadoGlobalCrDigital.ConnectionStringAtual;
        }
    }

    // Executor ADO.NET proprio deste arquivo (abre nova conexao por query)
    private List<Dictionary<string, object?>> RodarQueryTexto(string sql, ContextoExecucaoRotina ctx)
    {
        ctx.IncrementarSql();
        _contadorConsultasInterno++;
        var lista = new List<Dictionary<string, object?>>();

        using var conn = new NpgsqlConnection(_connStr);
        conn.Open();
        using var cmd = new NpgsqlCommand(sql, conn);
        cmd.CommandTimeout = 30;
        using var reader = cmd.ExecuteReader();

        while (reader.Read())
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < reader.FieldCount; c++)
            {
                dict[reader.GetName(c)] = reader.IsDBNull(c) ? null : reader.GetValue(c);
            }
            lista.Add(dict);
        }

        return lista;
    }

    public void AtualizarTermometroOcorrenciasReuniao(
        long reuniaoId,
        int plantaId,
        int totalPiaps,
        int totalTop3,
        int totalPlanosAbertos,
        int totalPlanosVermelhos)
    {
        try
        {
            var nivelAlerta = "NORMAL";
            if (totalTop3 >= 2 || totalPlanosVermelhos >= 2)
            {
                nivelAlerta = "ALTO";
            }
            else
            {
                if (totalPiaps >= 3 || totalPlanosAbertos >= 3)
                {
                    nivelAlerta = "MODERADO";
                }
            }

            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                TermometroReuniaoMemoria[reuniaoId] =
                    "P" + plantaId + "|" + nivelAlerta + "|piaps=" + totalPiaps + "|top3=" + totalTop3 + "|abertos=" + totalPlanosAbertos;
            }
        }
        catch
        {
        }
    }

    public int ContarPiapsAbertosPlantaNoDia(
        int plantaId,
        string periodoData,
        ContextoExecucaoRotina ctx,
        GerenciadorCrDigital gerenciador)
    {
        if (plantaId <= 0 || string.IsNullOrWhiteSpace(periodoData))
        {
            return 0;
        }

        var qtd = 0;
        try
        {
            var rows = RodarQueryTexto(
                "SELECT id, status FROM piap WHERE planta_id = " + plantaId +
                " AND CAST(criado_em AS DATE) = '" + periodoData.Trim() + "' LIMIT 20",
                ctx);

            for (var i = 0; i < rows.Count; i++)
            {
                var st = (ExtrairTexto(rows[i], "status") ?? "").ToUpperInvariant();
                if (st != "FECHADO" && st != "CONCLUIDO" && st != "RESOLVIDO")
                {
                    qtd++;
                }
            }
        }
        catch
        {
            // Nao derrubar dashboard quando contagem auxiliar de PIAP falhar
        }

        return qtd;
    }

    public List<Dictionary<string, object?>> BuscarEscalonamentosPorPiap(
        long piapId,
        ContextoExecucaoRotina ctx,
        GerenciadorCrDigital gerenciador)
    {
        var listaEsc = new List<Dictionary<string, object?>>();
        var escRows = RodarQueryTexto(
            "SELECT id, nivel_origem, nivel_destino, campo_escalonado_id, motivo, criado_em " +
            "FROM escalonamento WHERE piap_id = " + piapId + " ORDER BY id ASC",
            ctx);

        for (var i = 0; i < escRows.Count; i++)
        {
            var e = escRows[i];
            var escId = ExtrairLong(e, "id");
            var origem = ExtrairTexto(e, "nivel_origem") ?? "";
            var destino = ExtrairTexto(e, "nivel_destino") ?? "";
            var campoAnterior = ExtrairLongNullable(e, "campo_escalonado_id");
            var motivo = ExtrairTexto(e, "motivo") ?? "";

            var classificacaoSalto = gerenciador.ClassificarNivelHierarquico(origem, destino);
            RegistrarTrilhaEmMemoria(
                "PIAP#" + piapId + " ESC#" + escId + " " + origem + "->" + destino + " (" + classificacaoSalto + ")");

            listaEsc.Add(new Dictionary<string, object?>
            {
                ["id"] = escId,
                ["nivel_origem"] = origem,
                ["nivel_destino"] = destino,
                ["campo_escalonado_id"] = campoAnterior,
                ["motivo"] = motivo
            });
        }

        try
        {
            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                ProfundidadeCadeiaEscalonamento[piapId] = listaEsc.Count;
            }
        }
        catch
        {
        }

        return listaEsc;
    }

    // =========================================================================
    // ROTA 3: GET /api/piaps
    // =========================================================================
    public Dictionary<string, object?> ExecutarConsultaPiapsComCadeia(
        string? statusFiltro,
        string? apenasTop3Filtro,
        ContextoExecucaoRotina ctx,
        GerenciadorCrDigital gerenciador,
        out int statusCode)
    {
        statusCode = 200;
        var lista = new List<Dictionary<string, object?>>();

        try
        {
            var sb = new StringBuilder();
            sb.Append("SELECT id, planta_id, reuniao_id, criado_por, problema, impacto, acao_imediata, ");
            sb.Append("top3, go_and_see, suporte_solicitado, status, criado_em FROM piap WHERE 1=1");

            if (!string.IsNullOrWhiteSpace(statusFiltro))
            {
                var stLimpo = statusFiltro.Trim().ToUpperInvariant();
                if (!Regex.IsMatch(stLimpo, "^[A-Z0-9_]+$"))
                {
                    statusCode = 400;
                    return new Dictionary<string, object?>
                    {
                        ["erro"] = "Filtro de status inválido"
                    };
                }
                sb.Append(" AND UPPER(status) = '" + stLimpo + "'");
            }

            if (!string.IsNullOrWhiteSpace(apenasTop3Filtro))
            {
                var t3 = apenasTop3Filtro.Trim().ToLowerInvariant();
                if (t3 == "true" || t3 == "1" || t3 == "sim")
                {
                    sb.Append(" AND top3 = TRUE");
                }
                else if (t3 == "false" || t3 == "0" || t3 == "nao")
                {
                    sb.Append(" AND top3 = FALSE");
                }
            }

            sb.Append(" ORDER BY id ASC LIMIT " + EstadoGlobalCrDigital.LimitePadraoPiaps);

            var rows = RodarQueryTexto(sb.ToString(), ctx);

            for (var i = 0; i < rows.Count; i++)
            {
                var p = rows[i];
                var piapId = ExtrairLong(p, "id");
                var plantaId = ExtrairInt(p, "planta_id");
                var reuniaoId = ExtrairLong(p, "reuniao_id");
                var criadoPorId = ExtrairInt(p, "criado_por");
                var problema = ExtrairTexto(p, "problema") ?? "";
                var impacto = ExtrairTexto(p, "impacto") ?? "";
                var acaoImediata = ExtrairTexto(p, "acao_imediata") ?? "";
                var top3 = ExtrairBool(p, "top3");
                var goAndSee = ExtrairBool(p, "go_and_see");
                var suporteSolicitado = ExtrairBool(p, "suporte_solicitado");
                var statusPiap = ExtrairTexto(p, "status") ?? "";
                var criadoEmStr = ExtrairTimestamp(p, "criado_em");

                Interlocked.Increment(ref TotalPiapsProcessados);

                // Consulta 1 em loop: autor do PIAP
                Dictionary<string, object?>? autorObj = null;
                var autorRows = RodarQueryTexto(
                    "SELECT id, nome, cargo FROM pessoa WHERE id = " + criadoPorId,
                    ctx);

                if (autorRows.Count > 0)
                {
                    autorObj = new Dictionary<string, object?>
                    {
                        ["id"] = criadoPorId,
                        ["nome"] = ExtrairTexto(autorRows[0], "nome"),
                        ["cargo"] = ExtrairTexto(autorRows[0], "cargo")
                    };
                }

                // Consulta 2 em loop: escalonamentos do PIAP
                var escRows = RodarQueryTexto(
                    "SELECT id, nivel_origem, nivel_destino, campo_escalonado_id, motivo, criado_em " +
                    "FROM escalonamento WHERE piap_id = " + piapId + " ORDER BY id ASC",
                    ctx);

                var escalonamentos = new List<Dictionary<string, object?>>();
                var maiorNivelAtingido = 1;

                for (var eIdx = 0; eIdx < escRows.Count; eIdx++)
                {
                    var eRow = escRows[eIdx];
                    var escId = ExtrairLong(eRow, "id");
                    var nOrigem = ExtrairTexto(eRow, "nivel_origem") ?? "N1";
                    var nDestino = ExtrairTexto(eRow, "nivel_destino") ?? "N2";
                    var campoEscId = ExtrairLongNullable(eRow, "campo_escalonado_id");
                    var motivoEsc = ExtrairTexto(eRow, "motivo") ?? "";
                    var escCriadoEm = ExtrairTimestamp(eRow, "criado_em");

                    var ordemDest = gerenciador.ConverterNivelParaOrdem(nDestino);
                    if (ordemDest > maiorNivelAtingido)
                    {
                        maiorNivelAtingido = ordemDest;
                    }

                    UltimoMotivoEscalonamento = motivoEsc;

                    escalonamentos.Add(new Dictionary<string, object?>
                    {
                        ["id"] = escId,
                        ["nivel_origem"] = nOrigem,
                        ["nivel_destino"] = nDestino,
                        ["campo_escalonado_id"] = campoEscId,
                        ["motivo"] = motivoEsc,
                        ["criado_em"] = escCriadoEm
                    });
                }

                // Consulta 3 em loop: comentarios do PIAP
                var comRows = RodarQueryTexto(
                    "SELECT id, pessoa_id, texto, criado_em FROM comentario " +
                    "WHERE entidade_tipo = 'PIAP' AND entidade_id = " + piapId +
                    " ORDER BY criado_em DESC LIMIT 5",
                    ctx);

                var comentarios = new List<Dictionary<string, object?>>();

                for (var cIdx = 0; cIdx < comRows.Count; cIdx++)
                {
                    var comRow = comRows[cIdx];
                    var comPessoaId = ExtrairInt(comRow, "pessoa_id");
                    var autorComNome = "N/A";

                    // Consulta 4 em loop aninhado: autor de cada comentario
                    try
                    {
                        var pessoaComRows = RodarQueryTexto(
                            "SELECT nome FROM pessoa WHERE id = " + comPessoaId,
                            ctx);
                        if (pessoaComRows.Count > 0)
                        {
                            autorComNome = ExtrairTexto(pessoaComRows[0], "nome") ?? "N/A";
                        }
                    }
                    catch
                    {
                    }

                    comentarios.Add(new Dictionary<string, object?>
                    {
                        ["id"] = ExtrairLong(comRow, "id"),
                        ["autor"] = autorComNome,
                        ["texto"] = ExtrairTexto(comRow, "texto"),
                        ["criado_em"] = ExtrairTimestamp(comRow, "criado_em")
                    });
                }

                // Calculo auxiliar de prioridade operacional guardado em memoria
                var prioridadeCalculada = CalcularPrioridadeInternaPiap(
                    top3,
                    goAndSee,
                    suporteSolicitado,
                    statusPiap,
                    escalonamentos.Count,
                    maiorNivelAtingido,
                    impacto);

                RegistrarTrilhaEmMemoria(
                    "PIAP_LIST id=" + piapId +
                    " planta=" + plantaId +
                    " prio=" + prioridadeCalculada +
                    " esc=" + escalonamentos.Count +
                    " com=" + comentarios.Count);

                lista.Add(new Dictionary<string, object?>
                {
                    ["id"] = piapId,
                    ["planta_id"] = plantaId,
                    ["reuniao_id"] = reuniaoId,
                    ["criado_por"] = autorObj,
                    ["problema"] = problema,
                    ["impacto"] = impacto,
                    ["acao_imediata"] = acaoImediata,
                    ["top3"] = top3,
                    ["go_and_see"] = goAndSee,
                    ["suporte_solicitado"] = suporteSolicitado,
                    ["status"] = statusPiap,
                    ["criado_em"] = criadoEmStr,
                    ["escalonamentos"] = escalonamentos,
                    ["comentarios"] = comentarios
                });
            }

            return new Dictionary<string, object?>
            {
                ["total"] = lista.Count,
                ["tempo_ms"] = ctx.TempoDecorridoMs(),
                ["consultas_sql"] = ctx.ConsultasSqlNestaRequisicao,
                ["itens"] = lista
            };
        }
        catch (Exception ex)
        {
            statusCode = 500;
            return new Dictionary<string, object?>
            {
                ["erro"] = "Erro ao consultar PIAPS",
                ["detalhe"] = ex.Message
            };
        }
    }

    // =========================================================================
    // ROTA 4: GET /api/escalonamentos
    // =========================================================================
    public Dictionary<string, object?> ExecutarConsultaTrilhaEscalonamentos(
        string? nivelOrigemFiltro,
        string? nivelDestinoFiltro,
        ContextoExecucaoRotina ctx,
        GerenciadorCrDigital gerenciador,
        out int statusCode)
    {
        statusCode = 200;
        var itens = new List<Dictionary<string, object?>>();

        try
        {
            var sb = new StringBuilder();
            sb.Append("SELECT id, piap_id, nivel_origem, nivel_destino, campo_escalonado_id, motivo, criado_em ");
            sb.Append("FROM escalonamento WHERE 1=1");

            if (!string.IsNullOrWhiteSpace(nivelOrigemFiltro))
            {
                var orig = nivelOrigemFiltro.Trim().ToUpperInvariant();
                if (!Regex.IsMatch(orig, "^N[1-5]$"))
                {
                    statusCode = 400;
                    return new Dictionary<string, object?>
                    {
                        ["erro"] = "nivelOrigem inválido"
                    };
                }
                sb.Append(" AND nivel_origem = '" + orig + "'");
            }

            if (!string.IsNullOrWhiteSpace(nivelDestinoFiltro))
            {
                var dest = nivelDestinoFiltro.Trim().ToUpperInvariant();
                if (!Regex.IsMatch(dest, "^N[1-5]$"))
                {
                    statusCode = 400;
                    return new Dictionary<string, object?>
                    {
                        ["erro"] = "nivelDestino inválido"
                    };
                }
                sb.Append(" AND nivel_destino = '" + dest + "'");
            }

            sb.Append(" ORDER BY id ASC LIMIT " + EstadoGlobalCrDigital.LimitePadraoEscalonamentos);

            var escRows = RodarQueryTexto(sb.ToString(), ctx);

            for (var i = 0; i < escRows.Count; i++)
            {
                var e = escRows[i];
                var escId = ExtrairLong(e, "id");
                var piapId = ExtrairLong(e, "piap_id");
                var nivelOrigem = ExtrairTexto(e, "nivel_origem") ?? "";
                var nivelDestino = ExtrairTexto(e, "nivel_destino") ?? "";
                var campoEscalonadoId = ExtrairLongNullable(e, "campo_escalonado_id");
                var motivo = ExtrairTexto(e, "motivo") ?? "";
                var criadoEm = ExtrairTimestamp(e, "criado_em");

                Interlocked.Increment(ref TotalEscalonamentosRastreados);
                UltimoMotivoEscalonamento = motivo;

                // Consulta 1 em loop: resumo do PIAP associado
                Dictionary<string, object?>? piapResumo = null;
                var piapRows = RodarQueryTexto(
                    "SELECT id, problema, status, planta_id, top3, suporte_solicitado FROM piap WHERE id = " + piapId,
                    ctx);

                if (piapRows.Count > 0)
                {
                    var pRow = piapRows[0];
                    var pPlantaId = ExtrairInt(pRow, "planta_id");

                    // Verificacao auxiliar de planta (mais uma query em loop)
                    try
                    {
                        if (!EstadoGlobalCrDigital.CacheNomesPlanta.ContainsKey(pPlantaId))
                        {
                            var plAux = gerenciador.BuscarDadosBasicosPlanta(pPlantaId, ctx);
                            if (plAux.ContainsKey("nome") && plAux["nome"] != null)
                            {
                                lock (EstadoGlobalCrDigital.TravaGlobal)
                                {
                                    EstadoGlobalCrDigital.CacheNomesPlanta[pPlantaId] =
                                        Convert.ToString(plAux["nome"], CultureInfo.InvariantCulture) ?? "";
                                }
                            }
                        }
                    }
                    catch
                    {
                    }

                    piapResumo = new Dictionary<string, object?>
                    {
                        ["problema"] = ExtrairTexto(pRow, "problema"),
                        ["status"] = ExtrairTexto(pRow, "status"),
                        ["planta_id"] = pPlantaId
                    };
                }

                // Consulta 2 em loop: escalonamento anterior na cadeia rastreavel (campo_escalonado_id)
                Dictionary<string, object?>? anteriorObj = null;
                if (campoEscalonadoId.HasValue && campoEscalonadoId.Value > 0)
                {
                    var antRows = RodarQueryTexto(
                        "SELECT id, nivel_origem, nivel_destino, campo_escalonado_id " +
                        "FROM escalonamento WHERE id = " + campoEscalonadoId.Value,
                        ctx);

                    if (antRows.Count > 0)
                    {
                        anteriorObj = new Dictionary<string, object?>
                        {
                            ["id"] = ExtrairLong(antRows[0], "id"),
                            ["nivel_origem"] = ExtrairTexto(antRows[0], "nivel_origem"),
                            ["nivel_destino"] = ExtrairTexto(antRows[0], "nivel_destino")
                        };

                        // Rastreio recursivo ate 3 saltos anteriores para auditoria de profundidade
                        var profundidade = 2;
                        var cursorAnterior = ExtrairLongNullable(antRows[0], "campo_escalonado_id");
                        var guardLoop = 0;

                        while (cursorAnterior.HasValue && cursorAnterior.Value > 0 && guardLoop < 3)
                        {
                            guardLoop++;
                            try
                            {
                                var saltoRows = RodarQueryTexto(
                                    "SELECT id, campo_escalonado_id FROM escalonamento WHERE id = " + cursorAnterior.Value,
                                    ctx);
                                if (saltoRows.Count > 0)
                                {
                                    profundidade++;
                                    cursorAnterior = ExtrairLongNullable(saltoRows[0], "campo_escalonado_id");
                                }
                                else
                                {
                                    break;
                                }
                            }
                            catch
                            {
                                break;
                            }
                        }

                        try
                        {
                            lock (EstadoGlobalCrDigital.TravaGlobal)
                            {
                                ProfundidadeCadeiaEscalonamento[piapId] = profundidade;
                            }
                        }
                        catch
                        {
                        }
                    }
                }

                var tipoMovimento = gerenciador.ClassificarNivelHierarquico(nivelOrigem, nivelDestino);
                RegistrarTrilhaEmMemoria(
                    "ESC_LIST id=" + escId +
                    " piap=" + piapId +
                    " " + nivelOrigem + "->" + nivelDestino +
                    " tipo=" + tipoMovimento);

                itens.Add(new Dictionary<string, object?>
                {
                    ["id"] = escId,
                    ["piap_id"] = piapId,
                    ["nivel_origem"] = nivelOrigem,
                    ["nivel_destino"] = nivelDestino,
                    ["campo_escalonado_id"] = campoEscalonadoId,
                    ["escalonamento_anterior"] = anteriorObj,
                    ["motivo"] = motivo,
                    ["criado_em"] = criadoEm,
                    ["piap_resumo"] = piapResumo
                });
            }

            return new Dictionary<string, object?>
            {
                ["total"] = itens.Count,
                ["tempo_ms"] = ctx.TempoDecorridoMs(),
                ["consultas_sql"] = ctx.ConsultasSqlNestaRequisicao,
                ["itens"] = itens
            };
        }
        catch (Exception ex)
        {
            statusCode = 500;
            return new Dictionary<string, object?>
            {
                ["erro"] = "Erro ao consultar escalonamentos",
                ["detalhe"] = ex.Message
            };
        }
    }

    // =========================================================================
    // REGRAS INTERNAS DE PRIORIZACAO DE ANOMALIAS E CONVERSORES LOCAIS
    // =========================================================================

    public string CalcularPrioridadeInternaPiap(
        bool top3,
        bool goAndSee,
        bool suporteSolicitado,
        string? statusPiap,
        int totalEscalonamentos,
        int maiorNivelAtingido,
        string? impactoTexto)
    {
        var score = 0;

        if (top3)
        {
            score += 35;
        }
        if (goAndSee)
        {
            score += 20;
        }
        if (suporteSolicitado)
        {
            score += 25;
        }

        if (totalEscalonamentos >= 3)
        {
            score += 30;
        }
        else
        {
            if (totalEscalonamentos == 2)
            {
                score += 20;
            }
            else if (totalEscalonamentos == 1)
            {
                score += 10;
            }
        }

        if (maiorNivelAtingido >= 4)
        {
            score += 25;
        }
        else if (maiorNivelAtingido == 3)
        {
            score += 15;
        }

        if (!string.IsNullOrWhiteSpace(impactoTexto))
        {
            var imp = impactoTexto.ToUpperInvariant();
            if (imp.Contains("PARADA") || imp.Contains("SEGURAN") || imp.Contains("CRITIC"))
            {
                score += 25;
            }
            else if (imp.Contains("VELOCIDADE") || imp.Contains("PERDA") || imp.Contains("QUALIDADE"))
            {
                score += 10;
            }
        }

        var st = (statusPiap ?? "").Trim().ToUpperInvariant();
        if (st == "FECHADO" || st == "CONCLUIDO" || st == "RESOLVIDO")
        {
            score = score / 4;
        }

        if (score >= 80) return "P0_IMEDIATA";
        if (score >= 55) return "P1_ALTA";
        if (score >= 30) return "P2_MEDIA";
        return "P3_ROTINA";
    }

    private static void RegistrarTrilhaEmMemoria(string entrada)
    {
        try
        {
            lock (EstadoGlobalCrDigital.TravaGlobal)
            {
                if (FilaTrilhaEscalonamentosMemoria.Count > 400)
                {
                    FilaTrilhaEscalonamentosMemoria.RemoveRange(0, 100);
                }
                FilaTrilhaEscalonamentosMemoria.Add(DateTime.UtcNow.ToString("HH:mm:ss") + " | " + entrada);
            }
        }
        catch
        {
        }
    }

    private static string? ExtrairTexto(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return null;
        }
        return Convert.ToString(row[chave], CultureInfo.InvariantCulture);
    }

    private static int ExtrairInt(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return 0;
        }
        if (row[chave] is int i) return i;
        if (row[chave] is long l) return (int)l;
        if (int.TryParse(Convert.ToString(row[chave], CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static long ExtrairLong(Dictionary<string, object?>? row, string chave)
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

    private static long? ExtrairLongNullable(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return null;
        }
        if (row[chave] is long l) return l;
        if (row[chave] is int i) return i;
        var txt = Convert.ToString(row[chave], CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(txt))
        {
            return null;
        }
        if (long.TryParse(txt, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return null;
    }

    private static bool ExtrairBool(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return false;
        }
        if (row[chave] is bool b) return b;
        var txt = (Convert.ToString(row[chave], CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
        return txt == "t" || txt == "true" || txt == "1";
    }

    private static string ExtrairTimestamp(Dictionary<string, object?>? row, string chave)
    {
        if (row == null || !row.ContainsKey(chave) || row[chave] == null)
        {
            return "";
        }
        var v = row[chave];
        if (v is DateTime dt) return dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        if (v is DateTimeOffset dto) return dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        if (v is DateOnly d) return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
    }
}
