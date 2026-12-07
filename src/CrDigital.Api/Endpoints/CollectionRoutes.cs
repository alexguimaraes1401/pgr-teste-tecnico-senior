using CrDigital.Api.Contracts;
using CrDigital.Api.Data;
using Npgsql;
using System.Text.Json;

namespace CrDigital.Api.Endpoints;

public static class CollectionRoutes
{
    public static IEndpointRouteBuilder MapCollectionRoutes(this IEndpointRouteBuilder app)
    {
        var routes = app.MapGroup("/api");

        routes.MapGet("/reunioes", GetMeetingsAsync)
            .WithName("ListMeetings")
            .WithSummary("Lista reuniões com filtros e paginação por cursor.");

        routes.MapGet("/piaps", GetPiapsAsync)
            .WithName("ListPiaps")
            .WithSummary("Lista anomalias com escalonamentos e comentários recentes.")
            .WithDescription("O filtro top3 aceita true/false, 1/0 e sim/não.");

        routes.MapGet("/escalonamentos", GetEscalationsAsync)
            .WithName("ListEscalations")
            .WithSummary("Lista eventos de escalonamento e seus vínculos anteriores.");

        routes.MapGet("/dashboard/{plantaId:int}", GetDashboardAsync)
            .WithName("GetDashboard")
            .WithSummary("Lista snapshots paginados e KPIs detalhados da planta.");

        routes.MapGet("/reunioes/{id:long}/resumo", SummaryRoutes.GetMeetingSummaryAsync)
            .WithName("GetMeetingSummary")
            .WithSummary("Retorna o resumo consolidado de uma reunião.");

        return app;
    }

    private static async Task<IResult> GetMeetingsAsync(
        int? plantaId,
        string? nivel,
        string? turno,
        int? pageSize,
        string? cursor,
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        if (plantaId is < 1)
        {
            return Results.Problem(statusCode: 400, title: "plantaId deve ser positivo.");
        }

        var normalizedLevel = nivel?.Trim().ToUpperInvariant();
        if (normalizedLevel is not null && normalizedLevel is not ("N1" or "N2" or "N3" or "N4" or "N5"))
        {
            return Results.Problem(statusCode: 400, title: "nivel deve ser N1, N2, N3, N4 ou N5.");
        }

        var normalizedShift = NormalizeShift(turno);
        if (turno is not null && normalizedShift is null)
        {
            return Results.Problem(statusCode: 400, title: "turno deve ser A, B ou C.");
        }

        if (!PageRequest.TryCreate(pageSize, cursor, out var page))
        {
            return InvalidPage();
        }

        var fingerprint = CursorCodec.Fingerprint("reunioes", plantaId, normalizedLevel, normalizedShift);
        long afterId = 0;
        var hasCursor = page.Cursor is not null;
        if (hasCursor && !CursorCodec.TryDecodeId(page.Cursor, fingerprint, out afterId))
        {
            return InvalidCursor();
        }

        const string sql = """
            SELECT r.id, r.planta_id, COALESCE(p.nome || ' (' || p.codigo || ')', 'Unidade #' || r.planta_id) AS planta_nome,
                   r.nivel, r.data_reuniao, r.dia_semana, r.inicio, r.fim, r.status,
                   r.campo_timer_segundos, r.resumo_texto,
                   COALESCE(pres.total_participantes, 0) AS total_participantes,
                   COALESCE(pres.total_presentes, 0) AS total_presentes,
                   COALESCE(piaps.total_piaps, 0) AS total_piaps,
                   COALESCE(acoes.total_planos_abertos, 0) AS total_planos_abertos
            FROM reuniao r
            LEFT JOIN planta p ON p.id = r.planta_id
            LEFT JOIN LATERAL (
                SELECT COUNT(*) AS total_participantes,
                       COUNT(*) FILTER (WHERE ru.presente) AS total_presentes
                FROM reuniao_usuario ru WHERE ru.reuniao_id = r.id
            ) pres ON TRUE
            LEFT JOIN LATERAL (
                SELECT COUNT(*) AS total_piaps FROM piap pi WHERE pi.reuniao_id = r.id
            ) piaps ON TRUE
            LEFT JOIN LATERAL (
                SELECT COUNT(*) FILTER (WHERE NOT pa.concluido AND UPPER(pa.status) NOT IN ('CONCLUIDO', 'CANCELADO')) AS total_planos_abertos
                FROM plano_acao pa WHERE pa.reuniao_id = r.id
            ) acoes ON TRUE
            WHERE (@hasPlanta = FALSE OR r.planta_id = @plantaId)
              AND (@level = '' OR r.nivel = @level)
              AND (@hasCursor = FALSE OR r.id > @afterId)
              AND (@shift = '' OR
                   (@shift = 'A' AND EXTRACT(HOUR FROM r.inicio) >= 6 AND EXTRACT(HOUR FROM r.inicio) < 14) OR
                   (@shift = 'B' AND EXTRACT(HOUR FROM r.inicio) >= 14 AND EXTRACT(HOUR FROM r.inicio) < 22) OR
                   (@shift = 'C' AND (EXTRACT(HOUR FROM r.inicio) >= 22 OR EXTRACT(HOUR FROM r.inicio) < 6)))
            ORDER BY r.id ASC
            LIMIT @limit;
            """;

        var rows = await SqlQuery.ReadAsync(dataSource, sql, cancellationToken,
            ("hasPlanta", plantaId.HasValue), ("plantaId", plantaId ?? 0),
            ("level", normalizedLevel ?? ""), ("shift", normalizedShift ?? ""),
            ("hasCursor", hasCursor), ("afterId", afterId), ("limit", page.PageSize + 1));

        return Results.Ok(CreatePage(rows, page.PageSize, fingerprint));
    }

    private static async Task<IResult> GetPiapsAsync(
        string? status,
        string? top3,
        int? pageSize,
        string? cursor,
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        var normalizedStatus = status?.Trim().ToUpperInvariant();
        if (normalizedStatus is not null && (normalizedStatus.Length > 30 || normalizedStatus.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
        {
            return Results.Problem(statusCode: 400, title: "status contém caracteres inválidos.");
        }

        var normalizedTop3 = NormalizeTop3(top3, out var validTop3);
        if (!validTop3)
        {
            return Results.Problem(statusCode: 400, title: "top3 deve ser true/false, 1/0 ou sim/não.");
        }

        if (!PageRequest.TryCreate(pageSize, cursor, out var page))
        {
            return InvalidPage();
        }

        var fingerprint = CursorCodec.Fingerprint("piaps", normalizedStatus, normalizedTop3);
        long afterId = 0;
        var hasCursor = page.Cursor is not null;
        if (hasCursor && !CursorCodec.TryDecodeId(page.Cursor, fingerprint, out afterId))
        {
            return InvalidCursor();
        }

        const string sql = """
            WITH page AS (
                SELECT pi.* FROM piap pi
                WHERE (@status = '' OR UPPER(pi.status) = @status)
                  AND (@hasTop3 = FALSE OR pi.top3 = @top3)
                  AND (@hasCursor = FALSE OR pi.id > @afterId)
                ORDER BY pi.id ASC LIMIT @limit
            )
            SELECT pi.id, pi.planta_id, pi.reuniao_id,
                   CASE WHEN pessoa.id IS NULL THEN NULL ELSE jsonb_build_object('id', pessoa.id, 'nome', pessoa.nome, 'cargo', pessoa.cargo) END AS criado_por,
                   pi.problema, pi.impacto, pi.acao_imediata, pi.top3, pi.go_and_see,
                   pi.suporte_solicitado, pi.status, pi.criado_em,
                   COALESCE((
                       SELECT jsonb_agg(jsonb_build_object(
                           'id', e.id, 'nivel_origem', e.nivel_origem, 'nivel_destino', e.nivel_destino,
                           'campo_escalonado_id', e.campo_escalonado_id, 'motivo', e.motivo, 'criado_em', e.criado_em
                       ) ORDER BY e.id ASC) FROM escalonamento e WHERE e.piap_id = pi.id
                   ), '[]'::jsonb) AS escalonamentos,
                   COALESCE((
                       SELECT jsonb_agg(c.data ORDER BY c.criado_em DESC, c.id DESC)
                       FROM (
                           SELECT cm.id, cm.criado_em,
                                  jsonb_build_object('id', cm.id, 'autor', pe.nome, 'texto', cm.texto, 'criado_em', cm.criado_em) AS data
                           FROM comentario cm LEFT JOIN pessoa pe ON pe.id = cm.pessoa_id
                           WHERE cm.entidade_tipo = 'PIAP' AND cm.entidade_id = pi.id
                           ORDER BY cm.criado_em DESC, cm.id DESC LIMIT 5
                       ) c
                   ), '[]'::jsonb) AS comentarios
            FROM page pi LEFT JOIN pessoa ON pessoa.id = pi.criado_por
            ORDER BY pi.id ASC;
            """;

        var rows = await SqlQuery.ReadAsync(dataSource, sql, cancellationToken,
            ("status", normalizedStatus ?? ""), ("hasTop3", normalizedTop3.HasValue), ("top3", normalizedTop3 ?? false),
            ("hasCursor", hasCursor), ("afterId", afterId), ("limit", page.PageSize + 1));

        return Results.Ok(CreatePage(rows, page.PageSize, fingerprint));
    }

    private static async Task<IResult> GetEscalationsAsync(
        string? nivelOrigem,
        string? nivelDestino,
        int? pageSize,
        string? cursor,
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        var origin = NormalizeLevel(nivelOrigem);
        var destination = NormalizeLevel(nivelDestino);
        if ((nivelOrigem is not null && origin is null) || (nivelDestino is not null && destination is null))
        {
            return Results.Problem(statusCode: 400, title: "Níveis devem estar entre N1 e N5.");
        }

        if (!PageRequest.TryCreate(pageSize, cursor, out var page))
        {
            return InvalidPage();
        }

        var fingerprint = CursorCodec.Fingerprint("escalonamentos", origin, destination);
        long afterId = 0;
        var hasCursor = page.Cursor is not null;
        if (hasCursor && !CursorCodec.TryDecodeId(page.Cursor, fingerprint, out afterId))
        {
            return InvalidCursor();
        }

        const string sql = """
            WITH page AS (
                SELECT e.* FROM escalonamento e
                WHERE (@origin = '' OR e.nivel_origem = @origin)
                  AND (@destination = '' OR e.nivel_destino = @destination)
                  AND (@hasCursor = FALSE OR e.id > @afterId)
                ORDER BY e.id ASC LIMIT @limit
            )
            SELECT e.id, e.piap_id, e.nivel_origem, e.nivel_destino, e.campo_escalonado_id,
                   e.motivo, e.criado_em,
                   CASE WHEN anterior.id IS NULL THEN NULL ELSE jsonb_build_object(
                       'id', anterior.id, 'nivel_origem', anterior.nivel_origem,
                       'nivel_destino', anterior.nivel_destino
                   ) END AS escalonamento_anterior,
                   CASE WHEN pi.id IS NULL THEN NULL ELSE jsonb_build_object(
                       'problema', pi.problema, 'status', pi.status, 'planta_id', pi.planta_id
                   ) END AS piap_resumo
            FROM page e
            LEFT JOIN escalonamento anterior ON anterior.id = e.campo_escalonado_id
            LEFT JOIN piap pi ON pi.id = e.piap_id
            ORDER BY e.id ASC;
            """;

        var rows = await SqlQuery.ReadAsync(dataSource, sql, cancellationToken,
            ("origin", origin ?? ""), ("destination", destination ?? ""),
            ("hasCursor", hasCursor), ("afterId", afterId), ("limit", page.PageSize + 1));

        return Results.Ok(CreatePage(rows, page.PageSize, fingerprint));
    }

    private static async Task<IResult> GetDashboardAsync(
        int plantaId,
        int? dias,
        int? pageSize,
        string? cursor,
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        if (plantaId < 1 || dias is < 1 or > 30)
        {
            return Results.Problem(statusCode: 400, title: "plantaId deve ser positivo e dias deve estar entre 1 e 30.");
        }

        if (!PageRequest.TryCreate(pageSize, cursor, out var page))
        {
            return InvalidPage();
        }

        var effectiveSize = dias.HasValue ? Math.Min(page.PageSize, dias.Value) : page.PageSize;
        var fingerprint = CursorCodec.Fingerprint("dashboard", plantaId, dias);
        DateOnly afterPeriod = default;
        long afterId = 0;
        var hasCursor = page.Cursor is not null;
        if (hasCursor && !CursorCodec.TryDecodeSnapshot(page.Cursor, fingerprint, out afterPeriod, out afterId))
        {
            return InvalidCursor();
        }

        const string plantSql = "SELECT id, nome, codigo FROM planta WHERE id = @plantaId;";
        var plants = await SqlQuery.ReadAsync(dataSource, plantSql, cancellationToken, ("plantaId", plantaId));
        if (plants.Count == 0)
        {
            return Results.Problem(statusCode: 404, title: "Planta não encontrada.");
        }

        const string sql = """
            WITH windowed AS (
                SELECT s.* FROM dashboard_snapshot s
                WHERE s.planta_id = @plantaId
                ORDER BY s.periodo DESC, s.id DESC
                LIMIT CASE WHEN @days = 0 THEN 2147483647 ELSE @days END
            ), page AS (
                SELECT w.* FROM windowed w
                WHERE (@hasCursor = FALSE OR (w.periodo, w.id) < (@afterPeriod, @afterId))
                ORDER BY w.periodo DESC, w.id DESC LIMIT @limit
            )
            SELECT s.id, s.planta_id, s.periodo, s.delay, s.speed_loss, s.waste, s.oee,
                   COALESCE(s.kpi_json->>'tendencia', s.kpi_json->>'trend', 'ESTAVEL') AS tendencia,
                   s.recalculado,
                   COALESCE(jsonb_agg(jsonb_build_object(
                       'medicao_id', iv.id,
                       'indicador_id', i.id,
                       'nome', i.nome,
                       'unidade', i.unidade,
                       'real', COALESCE(iv.real, CASE i.nome
                           WHEN 'Delay' THEN s.delay WHEN 'Speed Loss' THEN s.speed_loss
                           WHEN 'Waste' THEN s.waste WHEN 'OEE' THEN s.oee END),
                       'acumulado', iv.acumulado,
                       'override_valor', CASE WHEN parsed.override_num IS NULL THEN NULL ELSE parsed.override_num END,
                       'meta', COALESCE(parsed.meta_num, i.meta),
                       'tipo_periodo', COALESCE(mi.tipo_periodo, 'DIA'),
                       'origem', COALESCE(iv.origem, 'SISTEMA'),
                       'limite_verde', i.limite_verde,
                       'limite_amarelo', i.limite_amarelo
                   ) ORDER BY i.id), '[]'::jsonb) AS kpis
            FROM page s
            JOIN indicador i ON i.ativo = TRUE
            LEFT JOIN LATERAL (
                SELECT val.*
                FROM indicador_valor val
                WHERE val.planta_id = s.planta_id AND val.indicador_id = i.id AND val.periodo = s.periodo
                ORDER BY val.id DESC LIMIT 1
            ) iv ON TRUE
            LEFT JOIN LATERAL (
                SELECT m.valor, m.tipo_periodo
                FROM meta_indicador m
                WHERE m.planta_id = s.planta_id AND m.indicador_id = i.id AND m.periodo = s.periodo
                ORDER BY m.id DESC LIMIT 1
            ) mi ON TRUE
            LEFT JOIN LATERAL (
                SELECT CASE WHEN NULLIF(replace(iv.override_valor, ',', '.'), '') ~ '^-?[0-9]+(\.[0-9]+)?$'
                            THEN replace(iv.override_valor, ',', '.')::double precision END AS override_num,
                       CASE WHEN NULLIF(replace(mi.valor, ',', '.'), '') ~ '^-?[0-9]+(\.[0-9]+)?$'
                            THEN replace(mi.valor, ',', '.')::double precision END AS meta_num
            ) parsed ON TRUE
            GROUP BY s.id, s.planta_id, s.periodo, s.delay, s.speed_loss, s.waste, s.oee, s.kpi_json, s.recalculado
            ORDER BY s.periodo DESC, s.id DESC;
            """;

        var rows = await SqlQuery.ReadAsync(dataSource, sql, cancellationToken,
            ("plantaId", plantaId), ("days", dias ?? 0), ("hasCursor", hasCursor),
            ("afterPeriod", afterPeriod), ("afterId", afterId), ("limit", effectiveSize + 1));

        foreach (var row in rows)
        {
            var projections = JsonSerializer.Deserialize<List<DashboardKpiProjection>>(row.Get<JsonElement>("kpis")) ?? [];
            row["kpis"] = projections.Select(ToDashboardKpiResponse).ToArray();
        }

        var result = CreatePage(rows, effectiveSize, fingerprint, GetSnapshotCursor);
        return Results.Ok(new
        {
            planta = new { id = plants[0].Get<int>("id"), nome = plants[0].Get<string>("nome"), codigo = plants[0].Get<string>("codigo") },
            result.Items,
            result.NextCursor,
            result.HasMore
        });
    }

    private static DashboardKpiResponse ToDashboardKpiResponse(DashboardKpiProjection projection)
    {
        var metrics = new KpiMetrics(
            projection.Real,
            projection.Accumulated,
            projection.OverrideValue,
            projection.Meta,
            projection.PeriodType,
            projection.Origin,
            projection.GreenLimit,
            projection.YellowLimit);

        return new DashboardKpiResponse(
            projection.MeasurementId,
            projection.IndicatorId,
            projection.Name,
            projection.Unit,
            metrics.Real,
            metrics.Accumulated,
            metrics.OverrideValue,
            metrics.EffectiveValue,
            metrics.Meta,
            metrics.PeriodType,
            metrics.Origin,
            metrics.TrafficLight(projection.Name));
    }

    private static PageEnvelope<Dictionary<string, object?>> CreatePage(
        List<Dictionary<string, object?>> rows,
        int pageSize,
        string fingerprint,
        Func<Dictionary<string, object?>, string, string>? cursorFactory = null)
    {
        var hasMore = rows.Count > pageSize;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var nextCursor = hasMore && rows.Count > 0
            ? cursorFactory?.Invoke(rows[^1], fingerprint) ?? CursorCodec.EncodeId(rows[^1].Get<long>("id"), fingerprint)
            : null;
        return new PageEnvelope<Dictionary<string, object?>>(rows, nextCursor, hasMore);
    }

    private static string GetSnapshotCursor(Dictionary<string, object?> row, string fingerprint) =>
        CursorCodec.EncodeSnapshot(row.Get<DateOnly>("periodo"), row.Get<long>("id"), fingerprint);

    private static string? NormalizeLevel(string? value)
    {
        var normalized = value?.Trim().ToUpperInvariant();
        return normalized is "N1" or "N2" or "N3" or "N4" or "N5" ? normalized : null;
    }

    private static string? NormalizeShift(string? value)
    {
        return value?.Trim().ToUpperInvariant() switch
        {
            null or "" => null,
            "A" or "MANHA" => "A",
            "B" or "TARDE" => "B",
            "C" or "NOITE" => "C",
            _ => null
        };
    }

    private static bool? NormalizeTop3(string? value, out bool isValid)
    {
        isValid = true;
        return value?.Trim().ToLowerInvariant() switch
        {
            null or "" => null,
            "true" or "1" or "sim" => true,
            "false" or "0" or "nao" or "não" => false,
            _ => InvalidTop3(out isValid)
        };
    }

    private static bool? InvalidTop3(out bool isValid)
    {
        isValid = false;
        return null;
    }

    private static IResult InvalidPage() =>
        Results.Problem(statusCode: 400, title: "pageSize deve estar entre 1 e 200 e o cursor deve ter no máximo 512 caracteres.");

    private static IResult InvalidCursor() =>
        Results.Problem(statusCode: 400, title: "Cursor inválido ou incompatível com os filtros informados.");
}