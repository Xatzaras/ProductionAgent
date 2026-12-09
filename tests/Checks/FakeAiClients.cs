using System.Text.Json;
using System.Net.Http.Json;

public sealed class FakeAiClients(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new Handler(send));
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => callback(request);
    }
    public static HttpResponseMessage Response(object decision) => new(System.Net.HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new {
            status="completed", output=new[]{new {type="message",content=new[]{new {type="output_text",text=JsonSerializer.Serialize(decision)}}}}
        })
    };
}
