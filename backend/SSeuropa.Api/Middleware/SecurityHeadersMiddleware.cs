namespace SSeuropa.Api.Middleware;

/// <summary>Baseline browser protections for API responses. Swagger is left alone so the dev UI still loads.</summary>
public class SecurityHeadersMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        headers["X-Permitted-Cross-Domain-Policies"] = "none";

        var path = context.Request.Path.Value ?? string.Empty;
        var swagger = path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase);
        if (!swagger)
            headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";

        if (!context.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment())
            headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";

        await next(context);
    }
}
