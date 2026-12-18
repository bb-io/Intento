using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Apps.Intento.Model.Dto;

public class IntentoLqaApiSubmitResponseDto
{
    [JsonProperty("id")]
    public string? Id { get; set; }
}

public class IntentoLqaApiOperationDto
{
    [JsonProperty("id")]
    public string? Id { get; set; }

    [JsonProperty("done")]
    public bool Done { get; set; }

    [JsonProperty("response")]
    public List<IntentoLqaApiResponseItemDto>? Response { get; set; }

    [JsonProperty("error")]
    public JToken? Error { get; set; }
}

public class IntentoLqaApiResponseItemDto
{
    [JsonProperty("results")]
    public List<IntentoLqaApiResultDto>? Results { get; set; }
}

public class IntentoLqaApiResultDto
{
    [JsonProperty("score")]
    public double? Score { get; set; }

    [JsonProperty("score_type")]
    public string? ScoreType { get; set; }

    [JsonProperty("output")]
    public JObject? Output { get; set; }
}

public class IntentoLqaApiBackgroundStateDto
{
    public string? WorkflowId { get; set; }

    public string SourceLanguage { get; set; } = string.Empty;

    public string TargetLanguage { get; set; } = string.Empty;

    public List<IntentoLqaApiOperationMappingDto> Operations { get; set; } = [];
}

public class IntentoLqaApiOperationMappingDto
{
    public string OperationId { get; set; } = string.Empty;

    public int UnitIndex { get; set; }

    public int SegmentIndex { get; set; }
}
