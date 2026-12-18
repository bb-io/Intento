namespace Apps.Intento.Polling;

public class IntentoLqaReviewMemory
{
    public DateTime? LastPollingTime { get; set; }

    public bool Triggered { get; set; }

    public List<string>? PendingOperationIds { get; set; }
}
