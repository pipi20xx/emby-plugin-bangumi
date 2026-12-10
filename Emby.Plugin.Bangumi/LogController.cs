using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Plugin.Bangumi;

[Route("/Bangumi/Logs", "GET")]
public class LogsRequest : IReturnVoid
{
}

[Route("/Bangumi/Logs/Clear", "POST")]
public class ClearLogsRequest : IReturnVoid
{
}

/// <summary>
/// 插件操作日志读取/清空接口。
/// </summary>
[Authenticated]
public class LogController : IService, IRequiresRequest
{
    public IRequest Request { get; set; } = null!;

    public async Task Get(LogsRequest request)
    {
        await WriteJson(new
        {
            Enabled = PluginLog.Enabled,
            Proxy = PluginLog.ProxyText(),
            Entries = PluginLog.Snapshot()
        });
    }

    public async Task Post(ClearLogsRequest request)
    {
        PluginLog.Clear();
        await WriteJson(new { Success = true });
    }

    private async Task WriteJson(object body)
    {
        var response = Request.Response;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = "application/json; charset=utf-8";
        await response.OutputWriter.WriteAsync(bytes);
        await response.CompleteAsync();
    }
}
