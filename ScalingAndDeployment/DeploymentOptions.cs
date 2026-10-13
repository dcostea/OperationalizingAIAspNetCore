namespace ScalingAndDeployment;

public sealed class DeploymentOptions
{
  public string ProviderBaseUrl { get; set; } = "http://localhost:5088";
  public bool PrimaryReady { get; set; } = true;
  public string Region { get; set; } = "local";
  public string Replica { get; set; } = Environment.MachineName;
}
