using Microsoft.AspNetCore.Mvc.Filters;

namespace CarCareTracker.Filter
{
    /// <summary>
    /// Runs actions that change records together with the inventory one at a time.
    /// Otherwise two simultaneous requests could return the same part twice or overwrite each other's stock.
    /// </summary>
    public class InventoryLockFilter : Attribute, IAsyncActionFilter
    {
        private static readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            await _lock.WaitAsync(context.HttpContext.RequestAborted);
            try
            {
                await next();
            }
            finally
            {
                _lock.Release();
            }
        }
    }
}
