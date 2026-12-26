namespace AnimeTracker.Api.Services.Mal;

/// <summary>Registers <see cref="IMalPublicListClient"/>, the fifth typed client on
/// <see cref="MalClient"/> (compare-with-a-mal-user design.md D3, D6). It has a method of its own so
/// that the test which shows a user's name reaching no log runs over the registration the app
/// runs with.</summary>
public static class MalPublicListClientRegistration
{
    public static IHttpClientBuilder AddMalPublicListClient(this IServiceCollection services) =>
        services.AddHttpClient<IMalPublicListClient, MalClient>(client =>
            {
                client.BaseAddress = new Uri("https://api.myanimelist.net/v2/");
            })
            // The client factory's own logging writes the path of every request, and this one's
            // paths hold the user's name.
            .RemoveAllLoggers()
            .AddHttpMessageHandler<MalAuthPacingHandler>();
}
