using CrDigital.Api.Data;
using Npgsql;
using CrDigital.Api.Contracts;
using System.Globalization;

namespace CrDigital.Api.Endpoints;

public static class SummaryRoutes
{
    public static async Task<IResult> GetMeetingSummaryAsync(
        long id,
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        if (id < 1)
        {
            return Results.Json(new { erro = "ID de reunião inválido" }, statusCode: 400);
        }

        const string meetingSql = """
            SELECT r.id, r.planta_id,
                   jsonb_build_object('nome', p.nome, 'codigo', p.codigo) AS planta,
                   r.nivel, r.data_reuniao, r.dia_semana, r.inicio, r.fim, r.status,
                   r.campo_timer_segundos, r.resumo_texto
            FROM reuniao r LEFT JOIN planta p ON p.id = r.planta_id
            WHERE r.id = @id;
            """;

        var meetingRows = await SqlQuery.ReadAsync(dataSource, meetingSql, cancellationToken, ("id", id));
        if (meetingRows.Count == 0)
        {
            return Results.Json(new { erro = "Reunião não encontrada" }, statusCode: 404);
        }

        const string participantsSql = """
            SELECT ru.pessoa_id, pe.nome, pe.email, pe.cargo, ru.presente, ru.papel
            FROM reuniao_usuario ru LEFT JOIN pessoa pe ON pe.id = ru.pessoa_id
            WHERE ru.reuniao_id = @id ORDER BY ru.pessoa_id;
            """;

        const string pillarsSql = """
            SELECT rp.pilar_id, p.descricao, p.ordem, rp.timer_segundos, rp.observacao
            FROM reuniao_pilar rp LEFT JOIN pilar p ON p.id = rp.pilar_id
            WHERE rp.reuniao_id = @id ORDER BY p.ordem, rp.pilar_id;
            """;

        const string indicatorsSql = """
            SELECT iv.id, iv.indicador_id, i.nome, i.unidade, iv.periodo, iv.real, iv.acumulado,
                   parsed.override_num AS override_valor,
                   COALESCE(parsed.meta_num, i.meta) AS meta,
                   COALESCE(mi.tipo_periodo, 'DIA') AS tipo_periodo,
                   COALESCE(iv.origem, 'SISTEMA') AS origem,
                   i.limite_verde, i.limite_amarelo
            FROM indicador_valor iv
            LEFT JOIN indicador i ON i.id = iv.indicador_id
            LEFT JOIN reuniao r ON r.id = iv.reuniao_id
            LEFT JOIN LATERAL (
                SELECT m.valor, m.tipo_periodo
                FROM meta_indicador m
                WHERE m.planta_id = r.planta_id AND m.indicador_id = iv.indicador_id AND m.periodo = iv.periodo
                ORDER BY m.id DESC LIMIT 1
            ) mi ON TRUE
            LEFT JOIN LATERAL (
                SELECT CASE WHEN NULLIF(replace(iv.override_valor, ',', '.'), '') ~ '^-?[0-9]+(\.[0-9]+)?$'
                            THEN replace(iv.override_valor, ',', '.')::double precision END AS override_num,
                       CASE WHEN NULLIF(replace(mi.valor, ',', '.'), '') ~ '^-?[0-9]+(\.[0-9]+)?$'
                            THEN replace(mi.valor, ',', '.')::double precision END AS meta_num
            ) parsed ON TRUE
            WHERE iv.reuniao_id = @id ORDER BY iv.id;
            """;

        const string actionsSql = """
            SELECT pa.id,
                   CASE WHEN pe.id IS NULL THEN NULL ELSE jsonb_build_object('id', pe.id, 'nome', pe.nome, 'cargo', pe.cargo) END AS dono,
                   pa.descricao, pa.prazo, pa.status, pa.semaforo, pa.concluido,
                   COALESCE((
                       SELECT jsonb_agg(jsonb_build_object('texto', c.texto, 'criado_em', c.criado_em) ORDER BY c.id)
                       FROM comentario c WHERE c.entidade_tipo = 'PLANO' AND c.entidade_id = pa.id
                   ), '[]'::jsonb) AS comentarios
            FROM plano_acao pa LEFT JOIN pessoa pe ON pe.id = pa.dono_id
            WHERE pa.reuniao_id = @id ORDER BY pa.id;
            """;

        const string piapsSql = """
            SELECT pi.id, pi.criado_por AS criado_por_id, pi.problema, pi.impacto, pi.acao_imediata,
                   pi.top3, pi.go_and_see, pi.suporte_solicitado, pi.status, pi.criado_em,
                   COALESCE((
                       SELECT jsonb_agg(jsonb_build_object(
                           'id', e.id, 'nivel_origem', e.nivel_origem, 'nivel_destino', e.nivel_destino,
                           'campo_escalonado_id', e.campo_escalonado_id, 'motivo', e.motivo, 'criado_em', e.criado_em
                       ) ORDER BY e.id)
                       FROM escalonamento e WHERE e.piap_id = pi.id
                   ), '[]'::jsonb) AS escalonamentos
            FROM piap pi WHERE pi.reuniao_id = @id ORDER BY pi.id;
            """;

        const string commentsSql = """
            SELECT c.id, pe.nome AS autor, c.texto, c.criado_em
            FROM comentario c LEFT JOIN pessoa pe ON pe.id = c.pessoa_id
            WHERE c.entidade_tipo = 'REUNIAO' AND c.entidade_id = @id
            ORDER BY c.id;
            """;

        var participants = await SqlQuery.ReadAsync(dataSource, participantsSql, cancellationToken, ("id", id));
        var pillars = await SqlQuery.ReadAsync(dataSource, pillarsSql, cancellationToken, ("id", id));
        var indicatorRows = await SqlQuery.ReadAsync(dataSource, indicatorsSql, cancellationToken, ("id", id));
        var indicators = indicatorRows.Select(ToMeetingKpiResponse).ToList();
        var actions = await SqlQuery.ReadAsync(dataSource, actionsSql, cancellationToken, ("id", id));
        var piaps = await SqlQuery.ReadAsync(dataSource, piapsSql, cancellationToken, ("id", id));
        var comments = await SqlQuery.ReadAsync(dataSource, commentsSql, cancellationToken, ("id", id));
        var pillarSeconds = pillars.Sum(pillar => pillar.Get<int>("timer_segundos"));

        return Results.Ok(new
        {
            reuniao = meetingRows[0],
            tempo_total_pilares_segundos = pillarSeconds,
            participantes = participants,
            pilares = pillars,
            indicadores = indicators,
            planos_acao = actions,
            piaps,
            comentarios = comments
        });
    }

    private static MeetingKpiResponse ToMeetingKpiResponse(IReadOnlyDictionary<string, object?> row)
    {
        var metrics = new KpiMetrics(
            ReadNullableDouble(row, "real"),
            ReadNullableDouble(row, "acumulado"),
            ReadNullableDouble(row, "override_valor"),
            ReadNullableDouble(row, "meta"),
            row.Get<string>("tipo_periodo"),
            row.Get<string>("origem"),
            ReadNullableDouble(row, "limite_verde"),
            ReadNullableDouble(row, "limite_amarelo"));

        var indicatorName = row.Get<string?>("nome");
        return new MeetingKpiResponse(
            row.Get<long>("id"),
            row.Get<int>("indicador_id"),
            indicatorName,
            row.Get<string?>("unidade"),
            row["periodo"] is DateOnly period ? period : null,
            metrics.Real,
            metrics.Accumulated,
            metrics.OverrideValue,
            metrics.EffectiveValue,
            metrics.Meta,
            metrics.PeriodType,
            metrics.Origin,
            metrics.TrafficLight(indicatorName ?? string.Empty));
    }

    private static double? ReadNullableDouble(IReadOnlyDictionary<string, object?> row, string key) =>
        row[key] is { } value
            ? Convert.ToDouble(value, CultureInfo.InvariantCulture)
            : null;
}