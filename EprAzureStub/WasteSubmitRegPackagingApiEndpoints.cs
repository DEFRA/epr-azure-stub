using Microsoft.AspNetCore.Mvc;

namespace EprAzureStub;

/// <summary>
/// The waste-submit-reg-packaging-api full-year route Waste Obligations' obligation calculation reads, shaped and
/// timed like production, and the controls a performance run uses to record and reset it.
/// </summary>
public static class WasteSubmitRegPackagingApiEndpoints
{
    public static void MapWasteSubmitRegPackagingApiEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/waste-submit-reg-packaging-api");

        group.MapGet(
            "/packaging/{packagingYear:int}/producer-material-totals-by-submitter",
            async (
                int packagingYear,
                [FromHeader(Name = "Authorization")] string? authorization,
                PackagingState state,
                TimeProvider timeProvider,
                ILoggerFactory loggerFactory,
                HttpContext context
            ) =>
            {
                if (authorization is null || !authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                    return Results.Unauthorized();

                if (!LegacyObligationCalculator.HasTargets(packagingYear + 1))
                    return Results.BadRequest();

                var call = state.NextCall(packagingYear);
                loggerFactory
                    .CreateLogger(nameof(WasteSubmitRegPackagingApiEndpoints))
                    .LogInformation(
                        "Packaging call {PackagingCall} (call {PackagingYearCall} for {PackagingYear}): waiting {PackagingDelayMs} ms, then sending {PackagingBytes} bytes",
                        call.Call,
                        call.YearCall,
                        packagingYear,
                        call.DelayMs,
                        call.Body.Length
                    );

                await Task.Delay(TimeSpan.FromMilliseconds(call.DelayMs), timeProvider, context.RequestAborted);
                state.Complete(call);

                return Results.Bytes(call.Body, "application/json");
            }
        );

        app.MapGet("/admin/packaging/{packagingYear:int}", (int packagingYear, PackagingState state) =>
            LegacyObligationCalculator.HasTargets(packagingYear + 1)
                ? Results.Ok(state.Summary(packagingYear))
                : Results.BadRequest()
        );

        app.MapPost("/admin/packaging/reset", (PackagingState state) =>
        {
            state.Reset();

            return Results.NoContent();
        });
    }
}
