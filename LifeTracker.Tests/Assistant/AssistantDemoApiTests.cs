using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LifeTracker.Configuration;
using LifeTracker.Infrastructure;
using LifeTracker.Services.Assistant;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LifeTracker.Tests.Assistant;

public class AssistantDemoApiTests
{
    [Fact]
    public async Task Demo_AllowsAuthenticatedAssistantWithFiveAskLimit()
    {
        using var factory = new LifeTrackerApiFactory();
        using var demo = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Demo");
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<OpenRouterOptions>(options => options.ApiKey = "test-key");
                services.AddHttpClient<OpenRouterChatService>().ConfigurePrimaryHttpMessageHandler(() => new AssistantHandler());
            });
        });
        using var client = demo.CreateClient();
        using var unauthorized = await client.GetAsync("/api/assistant/oldest-date");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", JwtTokenGenerator.Generate(TestJWT.Options));
        using var oldest = await client.GetAsync("/api/assistant/oldest-date");
        Assert.Equal(HttpStatusCode.OK, oldest.StatusCode);

        for (var i = 0; i < 5; i++)
        {
            using var answer = await client.PostAsJsonAsync("/api/assistant/ask", new { question = "What was my indoor CO2?" });
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }

        using var rejected = await client.PostAsJsonAsync("/api/assistant/ask", new { question = "What was my indoor CO2?" });
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
    }

    private sealed class AssistantHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = "Test answer" } } } })
            });
    }
}
