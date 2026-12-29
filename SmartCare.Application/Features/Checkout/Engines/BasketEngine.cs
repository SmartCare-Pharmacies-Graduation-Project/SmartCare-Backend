using SmartCare.Domain.Constants;
using SmartCare.Domain.Entities;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Checkout.Engines
{
    public record Basket(Client Client, IReadOnlyDictionary<Guid, int> Quantities, IReadOnlyDictionary<Guid, decimal> UnitPrices)
    {
        public decimal PriceOf(Guid productId, int quantity) => UnitPrices[productId] * quantity;
    }

    public interface IBasketEngine
    {
        /// <returns>The basket, or the reason it cannot be checked out.</returns>
        Task<(Basket? Basket, string? Error)> LoadAsync(string clientId, Guid cartId, CancellationToken ct);
    }

    /// <summary>Step 1: who is buying, and what.</summary>
    public class BasketEngine : IBasketEngine
    {
        private readonly ICheckoutStore _store;

        public BasketEngine(ICheckoutStore store) => _store = store;

        public async Task<(Basket? Basket, string? Error)> LoadAsync(string clientId, Guid cartId, CancellationToken ct)
        {
            var client = await _store.GetClientAsync(clientId, ct);
            if (client is null) return (null, SystemMessages.USER_NOT_FOUND);

            var cart = await _store.GetCartAsync(cartId, ct);
            if (cart is null || cart.ClientId != clientId) return (null, SystemMessages.CART_NOT_FOUND);
            if (!cart.Items.Any()) return (null, SystemMessages.CART_EMPTY);
            if (cart.Items.Any(i => i.Quantity <= 0)) return (null, "Cart contains an invalid quantity.");

            var lines = cart.Items.GroupBy(i => i.ProductId).ToList();
            return (new Basket(client,
                lines.ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity)),
                lines.ToDictionary(g => g.Key, g => g.First().UnitPrice)), null);
        }
    }
}
