namespace FlowForge.Core.Execution;

/// <summary>
/// One delivery, or several whose files trade names in a circle, so that none of them can be the first to give its name
/// up. Those are saved together or not at all.
/// </summary>
internal sealed record DeliveryStep(IReadOnlyList<Delivery> Deliveries);
