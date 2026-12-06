using System.Text.Json.Serialization;

namespace CrDigital.Api.Contracts;

public readonly record struct KpiMetrics(
    double? Real,
    double? Accumulated,
    double? OverrideValue,
    double? Meta,
    string PeriodType,
    string Origin,
    double? GreenLimit,
    double? YellowLimit)
{
    public double? EffectiveValue => OverrideValue ?? Real;

    public string TrafficLight(string indicatorName)
    {
        if (EffectiveValue is not double value || GreenLimit is not double green || YellowLimit is not double yellow)
        {
            return "VERMELHO";
        }

        if (string.Equals(indicatorName, "OEE", StringComparison.OrdinalIgnoreCase))
        {
            return value >= green ? "VERDE" : value >= yellow ? "AMARELO" : "VERMELHO";
        }

        return value <= green ? "VERDE" : value <= yellow ? "AMARELO" : "VERMELHO";
    }
}

public sealed record DashboardKpiResponse(
    [property: JsonPropertyName("medicao_id")] long? MeasurementId,
    [property: JsonPropertyName("indicador_id")] int IndicatorId,
    [property: JsonPropertyName("nome")] string Name,
    [property: JsonPropertyName("unidade")] string? Unit,
    [property: JsonPropertyName("real")] double? Real,
    [property: JsonPropertyName("acumulado")] double? Accumulated,
    [property: JsonPropertyName("override_valor")] double? OverrideValue,
    [property: JsonPropertyName("valor_efetivo")] double? EffectiveValue,
    [property: JsonPropertyName("meta")] double? Meta,
    [property: JsonPropertyName("tipo_periodo")] string PeriodType,
    [property: JsonPropertyName("origem")] string Origin,
    [property: JsonPropertyName("semaforo")] string TrafficLight);

public sealed record MeetingKpiResponse(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("indicador_id")] int IndicatorId,
    [property: JsonPropertyName("nome")] string? Name,
    [property: JsonPropertyName("unidade")] string? Unit,
    [property: JsonPropertyName("periodo")] DateOnly? Period,
    [property: JsonPropertyName("real")] double? Real,
    [property: JsonPropertyName("acumulado")] double? Accumulated,
    [property: JsonPropertyName("override_valor")] double? OverrideValue,
    [property: JsonPropertyName("valor_efetivo")] double? EffectiveValue,
    [property: JsonPropertyName("meta")] double? Meta,
    [property: JsonPropertyName("tipo_periodo")] string PeriodType,
    [property: JsonPropertyName("origem")] string Origin,
    [property: JsonPropertyName("semaforo")] string TrafficLight);

internal sealed record DashboardKpiProjection(
    [property: JsonPropertyName("medicao_id")] long? MeasurementId,
    [property: JsonPropertyName("indicador_id")] int IndicatorId,
    [property: JsonPropertyName("nome")] string Name,
    [property: JsonPropertyName("unidade")] string? Unit,
    [property: JsonPropertyName("real")] double? Real,
    [property: JsonPropertyName("acumulado")] double? Accumulated,
    [property: JsonPropertyName("override_valor")] double? OverrideValue,
    [property: JsonPropertyName("meta")] double? Meta,
    [property: JsonPropertyName("tipo_periodo")] string PeriodType,
    [property: JsonPropertyName("origem")] string Origin,
    [property: JsonPropertyName("limite_verde")] double? GreenLimit,
    [property: JsonPropertyName("limite_amarelo")] double? YellowLimit);