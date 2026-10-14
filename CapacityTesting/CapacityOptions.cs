namespace CapacityTesting;

public sealed class CapacityOptions
{
  public string Replica { get; set; } = "api-1";
  public int MaxConcurrency { get; set; } = 1;
}
