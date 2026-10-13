namespace ScalingAndDeployment;

public sealed class ProviderSimulatorOptions
{
  public int MaxConcurrency { get; set; } = 2;
  public int PrimaryLatencyMs { get; set; } = 400;
  public int SecondaryLatencyMs { get; set; } = 700;
}
