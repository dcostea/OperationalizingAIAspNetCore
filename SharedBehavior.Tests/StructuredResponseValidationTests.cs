using StructuredResponseValidation;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class StructuredResponseValidationTests
{
  [Theory]
  [InlineData(double.NaN)]
  [InlineData(double.PositiveInfinity)]
  [InlineData(double.NegativeInfinity)]
  public void Validate_NonFiniteConfidence_ReturnsSpecificViolation(double confidence)
  {
    TriageResult result = new()
    {
      Category = "Technical",
      Confidence = confidence,
      Summary = "The customer needs technical assistance."
    };

    List<string> violations = TriageResultValidator.Validate(result, "The application is unavailable.");

    Assert.Equal(["confidence_not_finite"], violations);
  }

  [Fact]
  public void Validate_BlankCategory_ReturnsRequiredViolation()
  {
    TriageResult result = new()
    {
      Category = "   ",
      Confidence = 0.8,
      Summary = "The customer needs help with an account issue."
    };

    List<string> violations = TriageResultValidator.Validate(result, "I cannot sign in.");

    Assert.Equal(["category_required"], violations);
  }
}