using System.Text.Json;

namespace JobAgent.Api.Practice;

/// <summary>A small pretend career site for testing the agent. It saves nothing and sends nothing anywhere.</summary>
public class PracticeSite
{
    private int _submissions;

    /// <summary>When null, any login is accepted. Creating an account sets it, in memory only.</summary>
    public string? ExpectedPassword { get; set; }
    public int Registrations { get; private set; }
    public int Submissions => _submissions;

    public async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) && request.Path == "/")
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await using var page = typeof(PracticeSite).Assembly.GetManifestResourceStream("practice.html")!;
            await page.CopyToAsync(context.Response.Body);
        }
        else if (HttpMethods.IsPost(request.Method) && request.Path == "/login")
        {
            var login = await JsonSerializer.DeserializeAsync<Login>(request.Body, JsonSerializerOptions.Web);
            var ok = !string.IsNullOrEmpty(login?.Password) && (ExpectedPassword is null || login.Password == ExpectedPassword);
            context.Response.StatusCode = ok ? 204 : 401;
        }
        else if (HttpMethods.IsPost(request.Method) && request.Path == "/register")
        {
            var login = await JsonSerializer.DeserializeAsync<Login>(request.Body, JsonSerializerOptions.Web);
            ExpectedPassword = login?.Password;
            Registrations++;
            context.Response.StatusCode = 204;
        }
        else if (HttpMethods.IsPost(request.Method) && request.Path == "/submit")
        {
            Interlocked.Increment(ref _submissions);
            context.Response.StatusCode = 204;
        }
        else context.Response.StatusCode = 404;
    }

    private record Login(string? Email, string? Password);
}
