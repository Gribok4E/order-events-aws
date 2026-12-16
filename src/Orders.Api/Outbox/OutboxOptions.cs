using System.ComponentModel.DataAnnotations;

namespace Orders.Api.Outbox;

/// <summary>Settings of the background service that publishes outbox messages.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    [Range(typeof(TimeSpan), "00:00:00.100", "00:01:00", ParseLimitsInInvariantCulture = true)]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    [Range(1, 100)]
    public int BatchSize { get; set; } = 25;
}
