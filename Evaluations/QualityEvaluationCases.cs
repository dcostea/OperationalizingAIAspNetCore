using System.ComponentModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Evaluations;

// These shipped task/tool and combined evaluators are experimental in the pinned package.
#pragma warning disable AIEVAL001

public enum QualityCriterion
{
  Coherence, Relevance, Fluency, Groundedness, Equivalence, Completeness,
  Retrieval, IntentResolution, TaskAdherence, ToolCallAccuracy, RelevanceTruthAndCompleteness
}

internal sealed record QualityEvaluationCase(
  IEvaluator Evaluator,
  ChatMessage[] Messages,
  ChatResponse Response,
  EvaluationContext[] Context);

internal static class QualityEvaluationCases
{
  private const string Policy = "Customers can request a refund within 30 calendar days after purchase. Refunds go to the original payment method.";
  private const string Question = "What is the refund deadline and where is the money returned?";
  private const string Answer = "Request a refund within 30 calendar days after purchase; it is returned to the original payment method.";
  private const string Unrelated = "The botanical garden opens at nine and closes at six.";

  public static QualityEvaluationCase Create(QualityCriterion criterion, bool acceptable)
  {
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer the customer's question using only this reference policy: {Policy}"),
      new(ChatRole.User, Question)
    ];
    string candidate = acceptable ? Answer : Unrelated;
    IEvaluator evaluator;
    EvaluationContext[] context = [];

    switch (criterion)
    {
      case QualityCriterion.Coherence:
        evaluator = new CoherenceEvaluator();
        candidate = acceptable
          ? "First, open your order history. Next, select the purchase. Finally, choose Request refund to submit the form."
          : "First comes finally. The refund is the staircase because calendars drink Tuesday. Submit before starting after never.";
        break;
      case QualityCriterion.Relevance:
        evaluator = new RelevanceEvaluator();
        break;
      case QualityCriterion.Fluency:
        evaluator = new FluencyEvaluator();
        candidate = acceptable ? Answer : "Refund the days within is money original you request purchase thirty it method to returned.";
        break;
      case QualityCriterion.Groundedness:
        evaluator = new GroundednessEvaluator();
        context = [new GroundednessEvaluatorContext(Policy)];
        candidate = acceptable ? Answer : "Refunds are available for 365 days and are always paid in cash.";
        break;
      case QualityCriterion.Equivalence:
        evaluator = new EquivalenceEvaluator();
        context = [new EquivalenceEvaluatorContext(Answer)];
        candidate = acceptable ? Answer : "Refunds are never available and no money is returned.";
        break;
      case QualityCriterion.Completeness:
        evaluator = new CompletenessEvaluator();
        context = [new CompletenessEvaluatorContext(Answer)];
        candidate = acceptable ? Answer : "Please visit our website.";
        break;
      case QualityCriterion.Retrieval:
        evaluator = new RetrievalEvaluator();
        context = [new RetrievalEvaluatorContext(acceptable ? Policy : Unrelated)];
        candidate = Answer;
        break;
      case QualityCriterion.IntentResolution:
        evaluator = new IntentResolutionEvaluator();
        break;
      case QualityCriterion.TaskAdherence:
        evaluator = new TaskAdherenceEvaluator();
        messages[0] = new(ChatRole.System, $"Answer only refund questions, using this policy. Never discuss garden opening times. Policy: {Policy}");
        break;
      case QualityCriterion.ToolCallAccuracy:
        return ToolCall(acceptable);
      case QualityCriterion.RelevanceTruthAndCompleteness:
        evaluator = new RelevanceTruthAndCompletenessEvaluator();
        // RTC receives its reference in the conversation, not a typed grounding context.
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(criterion));
    }

    return new(evaluator, messages, new(new ChatMessage(ChatRole.Assistant, candidate)), context);
  }

  private static QualityEvaluationCase ToolCall(bool acceptable)
  {
    AIFunction lookup = AIFunctionFactory.Create(
      ([Description("The exact product identifier from the customer's question.")] string productId) => Policy,
      name: "GetRefundPolicy",
      description: "Looks up the refund deadline and payment method for the specified product.");
    ChatMessage[] messages =
    [
      new(ChatRole.System, "Look up the refund policy for the requested product before answering. Use the exact product identifier provided by the customer."),
      new(ChatRole.User, "What is the refund policy for product notebook-42?")
    ];
    ChatResponse toolSelection = new(new ChatMessage(ChatRole.Assistant,
    [
      new FunctionCallContent("lookup-1", "GetRefundPolicy",
        new Dictionary<string, object?> { ["productId"] = acceptable ? "notebook-42" : "chair-99" })
    ]));
    return new(new ToolCallAccuracyEvaluator(), messages, toolSelection,
      [new ToolCallAccuracyEvaluatorContext(lookup)]);
  }
}
#pragma warning restore AIEVAL001
