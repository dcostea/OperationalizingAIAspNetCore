namespace ChatClientMiddleware;

public sealed record AnnouncementResponse(
  string? Answer,
  string OutputValidationOutcome,
  string? OutputValidationViolation);
