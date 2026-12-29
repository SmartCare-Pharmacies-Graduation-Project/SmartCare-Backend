using System.Net;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Deliveries
{
    public abstract class DeliveryHandlerBase
    {
        protected readonly IDeliveryStore Store;
        protected readonly IResponseHandler Respond;
        protected readonly TimeProvider Clock;

        protected DeliveryHandlerBase(IDeliveryStore store, IResponseHandler respond, TimeProvider clock)
        {
            Store = store;
            Respond = respond;
            Clock = clock;
        }

        protected DateTime Now => Clock.GetUtcNow().UtcDateTime;

        /// <summary>Maps broken business rules to 400 and lost races to 409.</summary>
        protected async Task<Response<T>> Guard<T>(Func<Task<Response<T>>> action)
        {
            try
            {
                return await action();
            }
            catch (Exception ex) when (ex is DomainException or InvalidOperationException or NotSupportedException)
            {
                return Respond.BadRequest<T>(ex.Message);
            }
            catch (ConcurrencyConflictException)
            {
                return new Response<T>
                {
                    StatusCode = HttpStatusCode.Conflict,
                    Succeeded = false,
                    Message = "This record changed while you were working on it. Refresh and try again."
                };
            }
        }
    }
}
