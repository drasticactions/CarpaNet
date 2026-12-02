using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ComAtproto.Space;

namespace SpacesSample;

// A minimal endpoint for space notifications: confirms registrations and receives updates
public sealed class NotifyEndpoint : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly JsonSerializerOptions _json;
    private readonly string _token;
    private readonly System.Threading.Channels.Channel<INotifySpaceUpdateInputUpdate> _updates =
        System.Threading.Channels.Channel.CreateUnbounded<INotifySpaceUpdateInputUpdate>();

    public NotifyEndpoint(int port, string token, JsonSerializerOptions json)
    {
        Url = $"http://localhost:{port}";
        _token = token;
        _json = json;
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public string Url { get; }

    public async Task<INotifySpaceUpdateInputUpdate> NextUpdateAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        return await _updates.Reader.ReadAsync(cts.Token);
    }

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (!_listener.IsListening)
            {
                return;
            }

            try
            {
                await HandleAsync(context);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Notify endpoint error: {ex.Message}");
                context.Response.StatusCode = 500;
            }
            finally
            {
                context.Response.Close();
            }
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        switch (context.Request.Url?.AbsolutePath)
        {
            case "/xrpc/com.atproto.space.confirmRegistration":
                var confirm = await JsonSerializer.DeserializeAsync(context.Request.InputStream, TypeInfo<ConfirmRegistrationInput>());
                if (confirm?.Token != _token)
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.OutputStream, new ConfirmRegistrationOutput { Challenge = confirm.Challenge }, TypeInfo<ConfirmRegistrationOutput>());
                break;

            case "/xrpc/com.atproto.space.notifySpaceUpdate":
                var notice = await JsonSerializer.DeserializeAsync(context.Request.InputStream, TypeInfo<NotifySpaceUpdateInput>());
                if (notice?.Token == _token)
                {
                    await _updates.Writer.WriteAsync(notice.Update);
                }

                context.Response.StatusCode = 200;
                break;

            default:
                context.Response.StatusCode = 404;
                break;
        }
    }

    private JsonTypeInfo<T> TypeInfo<T>() => (JsonTypeInfo<T>)_json.GetTypeInfo(typeof(T));
}
