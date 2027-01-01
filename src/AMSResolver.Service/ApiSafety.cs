namespace AMSResolver.Service;

internal static class ApiSafety
{
    internal static void UseResolverSafety(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var response = context.Response;
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; object-src 'none'; frame-ancestors 'none'";
            if (!context.Request.Path.StartsWithSegments("/api"))
            {
                await next();
                return;
            }
            response.Headers.CacheControl = "no-store";
            try { await next(); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception error) when (!response.HasStarted)
            {
                var invalid = error is BadHttpRequestException;
                if (!invalid)
                    app.Logger.LogError("API request {RequestId} failed ({Type})", context.TraceIdentifier, error.GetType().Name);
                response.StatusCode = invalid ? 400 : 500;
                await response.WriteAsJsonAsync(new
                {
                    error = invalid ? "Проверьте параметры запроса." : "Не удалось выполнить запрос. Повторите попытку.",
                    requestId = context.TraceIdentifier
                });
            }
        });
    }
}
