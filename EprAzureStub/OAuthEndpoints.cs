using System.Text.Json.Serialization;

namespace EprAzureStub;

public static class OAuthEndpoints
{
    // Use a fixed hour so clients can cache the token with a 60-second refresh margin.
    private const int TokenLifetimeSeconds = 3_600;

    public static void MapOAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(
            "/oauth2/v2.0/token",
            () => Results.Ok(new OAuthTokenResponse("access_token", TokenLifetimeSeconds))
        );
    }

    private sealed record OAuthTokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn
    );
}
