using System.Collections.Concurrent;
using System.ComponentModel;

namespace ChatClientMiddleware;

public static class OrderTools
{
  private static readonly ConcurrentDictionary<string, OrderState> Orders =
    new(StringComparer.OrdinalIgnoreCase);

  [Description("Reserve inventory for a new order.")]
  public static string Reserve(
    [Description("Order ID in ORD-1234 format.")] string orderId,
    [Description("Product code in SKU-123 format.")] string productCode,
    [Description("Quantity from 1 through 10.")] int quantity)
  {
    Orders[orderId] = new(OrderStatus.Reserved, productCode, quantity);
    return $"Order {orderId} reserved {quantity} unit(s) of {productCode}.";
  }

  [Description("Pay for an order that has reserved inventory.")]
  public static string Pay(
    [Description("Order ID in ORD-1234 format.")] string orderId,
    [Description("Tokenized payment reference beginning with tok_. Never pass card details.")] string paymentToken)
  {
    UpdateStatus(orderId, OrderStatus.Paid);
    return $"Payment authorized for order {orderId}.";
  }

  [Description("Deliver an order that has been paid.")]
  public static string Deliver(
    [Description("Order ID in ORD-1234 format.")] string orderId,
    [Description("Delivery destination without payment or secret data.")] string destination)
  {
    UpdateStatus(orderId, OrderStatus.Delivered);
    return $"Order {orderId} scheduled for delivery to {destination}.";
  }

  [Description("Refund an order that has been paid but not delivered.")]
  public static string Refund(
    [Description("Order ID in ORD-1234 format.")] string orderId,
    [Description("Short reason for the refund.")] string reason)
  {
    UpdateStatus(orderId, OrderStatus.Refunded);
    return $"Order {orderId} refunded because: {reason}.";
  }

  public static OrderStatus? GetStatus(string orderId) =>
    Orders.TryGetValue(orderId, out OrderState? order) ? order.Status : null;

  public static void Reset() => Orders.Clear();

  private static void UpdateStatus(string orderId, OrderStatus status)
  {
    OrderState order = Orders[orderId];
    Orders[orderId] = order with { Status = status };
  }

  private sealed record OrderState(OrderStatus Status, string ProductCode, int Quantity);
}
