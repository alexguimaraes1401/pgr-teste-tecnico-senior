using System.Collections;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace CrDigitalLegado;

// Modulo principal de inicializacao do servidor operacional CR Digital
// Mantido desde a migracao da planta Alfa - nao alterar ordem de leitura das variaveis de ambiente
public static class EstadoGlobalCrDigital
{
    public static string HostBanco = "localhost";
    public static string PortaBanco = "55432";
    public static string NomeBanco = "pgr_teste";
    public static string UsuarioBanco = "pgr_dev";
    public static string SenhaBanco = "pgr_dev_password";
    public static string ConnectionStringAtual = "";

    public static long TotalConsultasAcumuladas = 0;
    public static long TotalRequisicoesRecebidas = 0;
    public static long TotalErrosInternos = 0;
    public static string? UltimaRequisicaoEm = null;
    public static string UltimaRotaAcessada = "";
    public static int UltimaPlantaConsultadaId = 0;

    // Buffer mantido em memoria para diagnostico rapido no turno
    public static List<string> HistoricoEventosMemoria = new List<string>();
    public static Dictionary<string, int> AcessosPorRota = new Dictionary<string, int>();
    public static Dictionary<int, string> CacheNomesPlanta = new Dictionary<int, string>();
    public static Dictionary<int, Dictionary<string, object?>> CachePessoasRecentes = new Dictionary<int, Dictionary<string, object?>>();
    public static Hashtable TabelaAuxiliarSessao = new Hashtable();

    public static bool ModoCompatibilidadeTurnoAntigo = true;
    public static bool HabilitarRecalculoFallback = true;
    public static bool SilenciarErrosSecundarios = true;
    public static int LimitePadraoReunioes = 12;
    public static int LimitePadraoSnapshots = 10;
    public static int LimitePadraoPiaps = 12;
    public static int LimitePadraoEscalonamentos = 15;

    public static readonly object TravaGlobal = new object();

    public static void InicializarConfiguracao()
    {
        var envHost = Environment.GetEnvironmentVariable("PGR_DB_HOST");
        var envPort = Environment.GetEnvironmentVariable("PGR_DB_PORT");
        var envName = Environment.GetEnvironmentVariable("PGR_DB_NAME");
        var envUser = Environment.GetEnvironmentVariable("PGR_DB_USER");
        var envPass = Environment.GetEnvironmentVariable("PGR_DB_PASSWORD");

        if (!string.IsNullOrWhiteSpace(envHost))
        {
            HostBanco = envHost.Trim();
        }
        if (!string.IsNullOrWhiteSpace(envPort))
        {
            PortaBanco = envPort.Trim();
        }
        if (!string.IsNullOrWhiteSpace(envName))
        {
            NomeBanco = envName.Trim();
        }
        if (!string.IsNullOrWhiteSpace(envUser))
        {
            UsuarioBanco = envUser.Trim();
        }
        if (!string.IsNullOrWhiteSpace(envPass))
        {
            SenhaBanco = envPass.Trim();
        }

        // Pooling desativado por causa do incidente de conexoes presas no turno C (revisar depois da parada)
        ConnectionStringAtual =
            "Host=" + HostBanco +
            ";Port=" + PortaBanco +
            ";Database=" + NomeBanco +
            ";Username=" + UsuarioBanco +
            ";Password=" + SenhaBanco +
            ";Pooling=false;Timeout=10;Command Timeout=30;";

        TabelaAuxiliarSessao["boot_utc"] = DateTime.UtcNow.ToString("O");
        TabelaAuxiliarSessao["versao_rotina"] = "2.4.19-hotfix";
        TabelaAuxiliarSessao["planta_padrao"] = "ALFA";
    }

    public static void RegistrarEvento(string mensagem)
    {
        try
        {
            lock (TravaGlobal)
            {
                if (HistoricoEventosMemoria.Count > 500)
                {
                    HistoricoEventosMemoria.RemoveRange(0, 150);
                }
                HistoricoEventosMemoria.Add(DateTime.UtcNow.ToString("O") + " | " + mensagem);
            }
        }
        catch
        {
            // Nao interromper fluxo operacional por causa de registro em memoria
        }
    }

    public static void ContabilizarAcessoRota(string rota)
    {
        try
        {
            lock (TravaGlobal)
            {
                if (AcessosPorRota.ContainsKey(rota))
                {
                    AcessosPorRota[rota] = AcessosPorRota[rota] + 1;
                }
                else
                {
                    AcessosPorRota[rota] = 1;
                }
                UltimaRotaAcessada = rota;
            }
        }
        catch
        {
        }
    }
}

public class ContextoExecucaoRotina
{
    public long InicioMs;
    public int ConsultasSqlNestaRequisicao;
    public string RotaOriginal = "";
    public string CodigoRastreio = "";
    public List<string> AvisosInternos = new List<string>();
    public Dictionary<string, object?> Metadados = new Dictionary<string, object?>();

    public ContextoExecucaoRotina(string rota)
    {
        InicioMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ConsultasSqlNestaRequisicao = 0;
        RotaOriginal = rota;
        CodigoRastreio = "CR-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
    }

    public void IncrementarSql()
    {
        ConsultasSqlNestaRequisicao++;
        Interlocked.Increment(ref EstadoGlobalCrDigital.TotalConsultasAcumuladas);
    }

    public long TempoDecorridoMs()
    {
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var diff = agora - InicioMs;
        return diff < 0 ? 0 : diff;
    }
}

public class Program
{
    private static readonly JsonSerializerOptions OpcoesJsonPadrao = new JsonSerializerOptions
    {
        PropertyNamingPolicy = null,
        WriteIndented = false
    };

    public static async Task Main(string[] args)
    {
        EstadoGlobalCrDigital.InicializarConfiguracao();

        var portaTexto = Environment.GetEnvironmentVariable("PORT");
        if (string.IsNullOrWhiteSpace(portaTexto))
        {
            portaTexto = "3300";
        }

        if (args != null && args.Length > 0)
        {
            for (var idx = 0; idx < args.Length; idx++)
            {
                if (args[idx] == "--port" && idx + 1 < args.Length)
                {
                    portaTexto = args[idx + 1];
                }
            }
        }

        var listener = new HttpListener();
        listener.Prefixes.Add("http://+:" + portaTexto + "/");

        try
        {
            listener.Start();
        }
        catch (HttpListenerException)
        {
            // Fallback local quando bind curinga nao esta disponivel no host Windows sem permissao
            listener = new HttpListener();
            listener.Prefixes.Add("http://localhost:" + portaTexto + "/");
            listener.Prefixes.Add("http://127.0.0.1:" + portaTexto + "/");
            listener.Start();
        }

        Console.WriteLine("CR Digital legado ouvindo em http://localhost:" + portaTexto);
        EstadoGlobalCrDigital.RegistrarEvento("Servidor iniciado na porta " + portaTexto);

        var encerrando = false;
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            encerrando = true;
            try
            {
                listener.Stop();
            }
            catch
            {
            }
        };

        while (!encerrando && listener.IsListening)
        {
            HttpListenerContext? contextoHttp = null;
            try
            {
                contextoHttp = await listener.GetContextAsync();
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                continue;
            }

            if (contextoHttp != null)
            {
                _ = Task.Run(() => ProcessarRequisicaoHttp(contextoHttp));
            }
        }
    }

    private static void ProcessarRequisicaoHttp(HttpListenerContext httpContext)
    {
        Interlocked.Increment(ref EstadoGlobalCrDigital.TotalRequisicoesRecebidas);
        EstadoGlobalCrDigital.UltimaRequisicaoEm = DateTime.UtcNow.ToString("O");

        var req = httpContext.Request;
        var res = httpContext.Response;
        var caminho = req.Url != null ? req.Url.AbsolutePath : "/";
        var metodo = req.HttpMethod != null ? req.HttpMethod.ToUpperInvariant() : "GET";
        var ctx = new ContextoExecucaoRotina(caminho);

        EstadoGlobalCrDigital.ContabilizarAcessoRota(metodo + " " + caminho);

        try
        {
            if (metodo != "GET")
            {
                EnviarJson(res, 405, new Dictionary<string, object?>
                {
                    ["erro"] = "Método não permitido",
                    ["metodo_recebido"] = metodo
                });
                return;
            }

            if (caminho == "/health" || caminho == "/health/")
            {
                ProcessarHealthCheckDireto(res, ctx);
                return;
            }

            // Instanciacao direta dos processadores principais a cada requisicao
            var gerenciador = new GerenciadorCrDigital();
            var motorIndicadores = new MotorIndicadoresLegado();
            var processadorOcorrencias = new ProcessadorOcorrenciasRotina();

            if (caminho == "/api/reunioes" || caminho == "/api/reunioes/")
            {
                var plantaIdParam = req.QueryString["plantaId"];
                var nivelParam = req.QueryString["nivel"];
                var turnoParam = req.QueryString["turno"];

                var retornoReunioes = gerenciador.ExecutarListagemReunioesComConsolidacao(
                    plantaIdParam,
                    nivelParam,
                    turnoParam,
                    ctx,
                    motorIndicadores,
                    processadorOcorrencias,
                    out var codigoStatusReunioes);

                EnviarJson(res, codigoStatusReunioes, retornoReunioes);
                return;
            }

            if (caminho.StartsWith("/api/dashboard/", StringComparison.Ordinal))
            {
                var partesDash = caminho.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var plantaIdTexto = partesDash.Length >= 3 ? partesDash[2] : "";
                var janelaDiasTexto = req.QueryString["dias"];

                var retornoDash = motorIndicadores.ExecutarDashboardCompletoPlanta(
                    plantaIdTexto,
                    janelaDiasTexto,
                    ctx,
                    gerenciador,
                    processadorOcorrencias,
                    out var codigoStatusDash);

                EnviarJson(res, codigoStatusDash, retornoDash);
                return;
            }

            if (caminho == "/api/piaps" || caminho == "/api/piaps/")
            {
                var statusFiltro = req.QueryString["status"];
                var apenasTop3 = req.QueryString["top3"];

                var retornoPiaps = processadorOcorrencias.ExecutarConsultaPiapsComCadeia(
                    statusFiltro,
                    apenasTop3,
                    ctx,
                    gerenciador,
                    out var codigoStatusPiaps);

                EnviarJson(res, codigoStatusPiaps, retornoPiaps);
                return;
            }

            if (caminho == "/api/escalonamentos" || caminho == "/api/escalonamentos/")
            {
                var nivelOrigemFiltro = req.QueryString["nivelOrigem"];
                var nivelDestinoFiltro = req.QueryString["nivelDestino"];

                var retornoEsc = processadorOcorrencias.ExecutarConsultaTrilhaEscalonamentos(
                    nivelOrigemFiltro,
                    nivelDestinoFiltro,
                    ctx,
                    gerenciador,
                    out var codigoStatusEsc);

                EnviarJson(res, codigoStatusEsc, retornoEsc);
                return;
            }

            if (caminho.StartsWith("/api/reunioes/", StringComparison.Ordinal) &&
                (caminho.EndsWith("/resumo", StringComparison.Ordinal) || caminho.EndsWith("/resumo/", StringComparison.Ordinal)))
            {
                var partesResumo = caminho.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var reuniaoIdTexto = partesResumo.Length >= 3 ? partesResumo[2] : "";

                var retornoResumo = gerenciador.ExecutarMontagemResumoCompletoReuniao(
                    reuniaoIdTexto,
                    ctx,
                    motorIndicadores,
                    processadorOcorrencias,
                    out var codigoStatusResumo);

                EnviarJson(res, codigoStatusResumo, retornoResumo);
                return;
            }

            EnviarJson(res, 404, new Dictionary<string, object?>
            {
                ["erro"] = "Rota não encontrada",
                ["caminho"] = caminho
            });
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref EstadoGlobalCrDigital.TotalErrosInternos);
            EstadoGlobalCrDigital.RegistrarEvento("ERRO_HTTP " + caminho + " => " + ex.Message);
            try
            {
                EnviarJson(res, 500, new Dictionary<string, object?>
                {
                    ["erro"] = "Erro interno",
                    ["detalhe"] = ex.Message
                });
            }
            catch
            {
                // Cliente desconectou antes de receber resposta
            }
        }
    }

    private static void ProcessarHealthCheckDireto(HttpListenerResponse res, ContextoExecucaoRotina ctx)
    {
        var bancoOk = false;
        string? erroBanco = null;

        try
        {
            ctx.IncrementarSql();
            using var conn = new NpgsqlConnection(EstadoGlobalCrDigital.ConnectionStringAtual);
            conn.Open();
            using var cmd = new NpgsqlCommand("SELECT 1", conn);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                var val = reader.GetInt32(0);
                if (val == 1)
                {
                    bancoOk = true;
                }
            }
        }
        catch (Exception ex)
        {
            erroBanco = ex.Message;
            bancoOk = false;
        }

        if (bancoOk)
        {
            EnviarJson(res, 200, new Dictionary<string, object?>
            {
                ["status"] = "ok",
                ["servico"] = "cr-digital-legado",
                ["banco"] = "postgres",
                ["ultimaRequisicaoEm"] = EstadoGlobalCrDigital.UltimaRequisicaoEm,
                ["consultasAcumuladas"] = Interlocked.Read(ref EstadoGlobalCrDigital.TotalConsultasAcumuladas)
            });
        }
        else
        {
            EnviarJson(res, 500, new Dictionary<string, object?>
            {
                ["status"] = "erro",
                ["servico"] = "cr-digital-legado",
                ["banco"] = "offline",
                ["detalhe"] = erroBanco ?? "Falha ao verificar banco"
            });
        }
    }

    public static void EnviarJson(HttpListenerResponse res, int statusCode, object payload)
    {
        var json = JsonSerializer.Serialize(payload, OpcoesJsonPadrao);
        var bytes = Encoding.UTF8.GetBytes(json);
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        res.Headers["x-content-type-options"] = "nosniff";
        res.ContentLength64 = bytes.Length;
        using var output = res.OutputStream;
        output.Write(bytes, 0, bytes.Length);
    }
}
