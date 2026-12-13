using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Models;
using Microsoft.Identity.Client;

namespace MailDigitalEmployee.App.Services;

public sealed class MicrosoftTodoService
{
    private static readonly string[] Scopes = ["Tasks.ReadWrite"];
    private static readonly HttpClient Http = new() { BaseAddress = new Uri("https://graph.microsoft.com/v1.0/") };
    private readonly IPublicClientApplication _app;

    public MicrosoftTodoService(string clientId)
    {
        if (!Guid.TryParse(clientId, out _)) throw new InvalidOperationException("Entra 应用 Client ID 格式无效。");
        _app = CreatePublicClient(clientId, clientId);
    }

    private static IPublicClientApplication CreatePublicClient(string clientId, string cacheKey)
    {
        var app = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority("https://login.microsoftonline.com/consumers")
            .WithDefaultRedirectUri()
            .Build();
        MsalTokenCache.Bind(app.UserTokenCache, cacheKey);
        return app;
    }

    public async Task<string> AuthorizeAsync(CancellationToken cancellationToken)
    {
        var result = await AcquireTokenAsync(cancellationToken, forceInteractive: true);
        return result.Account.Username;
    }

    public async Task<string> TestConnectionAsync(CancellationToken cancellationToken)
    {
        var token = await AcquireTokenAsync(cancellationToken, allowInteractive: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "me/todo/lists?$top=1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return token.Account.Username;
    }

    public async Task<CreatedTodoTask> CreateTaskAsync(string listName, ActionItem item, CancellationToken cancellationToken, bool allowInteractive = true)
    {
        WorkspaceProfile.RequireTest(item.IsTest);
        if (WorkspaceProfile.IsDemonstration)
        {
            listName = WorkspaceProfile.TestListName;
            item.SuggestedTitle = WorkspaceProfile.TestTitle(item.SuggestedTitle);
        }
        var token = await AcquireTokenAsync(cancellationToken, allowInteractive: allowInteractive);
        var listId = await ResolveListIdAsync(token.AccessToken, listName, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        request.Content = JsonContent.Create(new
        {
            title = item.SuggestedTitle,
            importance = item.Priority == "高" ? "high" : item.Priority == "低" ? "low" : "normal",
            dueDateTime = item.DueDate is null ? null : new { dateTime = item.DueDate.Value.ToString("yyyy-MM-ddT17:00:00"), timeZone = "China Standard Time" },
            body = new { contentType = "text", content = BuildTaskBody(item) },
        });
        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = json.RootElement;
        var taskId = root.GetProperty("id").GetString() ?? throw new InvalidOperationException("Microsoft To Do 未返回任务 ID。");
        var lastModified = root.TryGetProperty("lastModifiedDateTime", out var modifiedElement)
            && DateTimeOffset.TryParse(modifiedElement.GetString(), out var parsedModified) ? parsedModified : (DateTimeOffset?)null;
        return new CreatedTodoTask(taskId, listId, lastModified);
    }

    public static string BuildTaskBody(ActionItem item)
    {
        var originalExcerpt = string.IsNullOrWhiteSpace(item.Body) ? "（无正文）" : item.Body.Trim();
        if (originalExcerpt.Length > 2000) originalExcerpt = originalExcerpt[..2000] + "…";

        var text = new StringBuilder();
        text.AppendLine("【AI 邮件摘要】");
        text.AppendLine(string.IsNullOrWhiteSpace(item.Summary) ? item.Subject : item.Summary.Trim());
        text.AppendLine();
        text.AppendLine("【任务信息】");
        text.AppendLine($"任务：{item.SuggestedTitle}");
        text.AppendLine($"截止日期：{(item.DueDate is null ? "未指定" : item.DueDate.Value.ToString("yyyy-MM-dd"))}");
        text.AppendLine($"优先级：{item.Priority}");
        text.AppendLine();
        text.AppendLine("【邮件来源】");
        text.AppendLine($"主题：{item.Subject}");
        text.AppendLine($"发件人：{item.Sender}");
        text.AppendLine($"收件时间：{item.ReceivedAt.LocalDateTime:yyyy-MM-dd HH:mm}");
        text.AppendLine();
        text.AppendLine("【AI 识别依据】");
        text.AppendLine(item.Reason);
        text.AppendLine();
        text.AppendLine("【原邮件正文节选】");
        text.Append(originalExcerpt);
        return text.ToString();
    }

    public async Task<TodoTaskSyncResult> GetTaskStatesAsync(string listName, bool allowInteractive, CancellationToken cancellationToken)
    {
        var token = await AcquireTokenAsync(cancellationToken, allowInteractive: allowInteractive);
        var listId = await ResolveListIdAsync(token.AccessToken, listName, cancellationToken);
        var states = new Dictionary<string, TodoTaskState>(StringComparer.Ordinal);
        string? nextUrl = $"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks?$select=id,status,lastModifiedDateTime";
        while (!string.IsNullOrWhiteSpace(nextUrl))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, nextUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            using var response = await Http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            foreach (var task in json.RootElement.GetProperty("value").EnumerateArray())
            {
                var id = task.GetProperty("id").GetString();
                if (string.IsNullOrWhiteSpace(id)) continue;
                var status = task.TryGetProperty("status", out var statusElement) ? statusElement.GetString() ?? "" : "";
                var lastModified = task.TryGetProperty("lastModifiedDateTime", out var modifiedElement)
                    && DateTimeOffset.TryParse(modifiedElement.GetString(), out var parsedModified) ? parsedModified : (DateTimeOffset?)null;
                states[id] = new TodoTaskState(status, lastModified);
            }
            nextUrl = json.RootElement.TryGetProperty("@odata.nextLink", out var nextElement) ? nextElement.GetString() : null;
        }
        return new TodoTaskSyncResult(listId, states);
    }

    public async Task<string?> GetCachedAccountAsync()
        => (await _app.GetAccountsAsync()).FirstOrDefault()?.Username;
    public IRemoteTodoGateway TaskGateway(string listName)=>new GraphTodoGateway(async ct=>
    {
        var token=await AcquireTokenAsync(ct,allowInteractive:false);
        return (token.AccessToken,token.Account.HomeAccountId.Identifier);
    },_app.AppConfig.ClientId,listName);

    public async Task<IReadOnlyList<DailyWorkTask>> GetDailyWorkTasksAsync(string listName, CancellationToken cancellationToken)
    {
        if (WorkspaceProfile.IsDemonstration)
            throw new InvalidOperationException("演示区工作总结使用本机测试记录。");
        var token = await AcquireTokenAsync(cancellationToken, allowInteractive: false);
        var listId = await ResolveListIdAsync(token.AccessToken, listName, cancellationToken);
        var tasks = new List<DailyWorkTask>();
        string? next = $"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks?$select=id,title,status,completedDateTime,dueDateTime,body";
        while (!string.IsNullOrEmpty(next))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            using var response = await Http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            foreach (var task in json.RootElement.GetProperty("value").EnumerateArray())
            {
                tasks.Add(new DailyWorkTask(task.GetProperty("id").GetString()!,
                    task.GetProperty("title").GetString() ?? "未命名任务",
                    task.GetProperty("status").GetString() == "completed",
                    ReadGraphDate(task, "completedDateTime"), ReadGraphDate(task, "dueDateTime")));
            }
            next = json.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
        }
        return tasks;
    }

    private static DateTimeOffset? ReadGraphDate(JsonElement task, string property)
    {
        if (!task.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("dateTime", out var date)) return null;
        var text = date.GetString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.EndsWith('Z') || text.LastIndexOf('+') > 9)
            return DateTimeOffset.TryParse(text, out var offset) ? offset : null;
        if (!DateTime.TryParse(text, out var parsed)) return null;
        var zoneName = value.TryGetProperty("timeZone", out var zone) ? zone.GetString() : "UTC";
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(zoneName ?? "UTC");
        return new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), timeZone.GetUtcOffset(parsed));
    }

    private async Task<AuthenticationResult> AcquireTokenAsync(CancellationToken cancellationToken, bool forceInteractive = false, bool allowInteractive = true)
    {
        if (!forceInteractive)
        {
            var account = (await _app.GetAccountsAsync()).FirstOrDefault();
            if (account is not null)
            {
                try { return await _app.AcquireTokenSilent(Scopes, account).ExecuteAsync(cancellationToken); }
                catch (MsalUiRequiredException) when (allowInteractive) { }
                catch (MsalUiRequiredException ex) { throw new TodoAuthorizationRequiredException("Microsoft To Do 登录已过期，请重新授权。", ex); }
            }
        }
        if (!allowInteractive) throw new TodoAuthorizationRequiredException("Microsoft To Do 尚未授权，请在「待办与同步」中登录。");
        return await _app.AcquireTokenInteractive(Scopes).WithPrompt(Prompt.SelectAccount).ExecuteAsync(cancellationToken);
    }

    private static async Task<string> ResolveListIdAsync(string accessToken, string listName, CancellationToken cancellationToken, bool createIfMissing = false)
    {
        if (WorkspaceProfile.IsDemonstration) listName = WorkspaceProfile.TestListName;
        using var request = new HttpRequestMessage(HttpMethod.Get, "me/todo/lists");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var lists = json.RootElement.GetProperty("value").EnumerateArray().Select(x => x.Clone()).ToList();
        var next = json.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
        while (!string.IsNullOrEmpty(next))
        {
            using var nextRequest = new HttpRequestMessage(HttpMethod.Get, next);
            nextRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var nextResponse = await Http.SendAsync(nextRequest, cancellationToken);
            await EnsureSuccessAsync(nextResponse, cancellationToken);
            using var page = JsonDocument.Parse(await nextResponse.Content.ReadAsStringAsync(cancellationToken));
            lists.AddRange(page.RootElement.GetProperty("value").EnumerateArray().Select(x => x.Clone()));
            next = page.RootElement.TryGetProperty("@odata.nextLink", out var nextLink) ? nextLink.GetString() : null;
        }
        var match = lists.FirstOrDefault(x => string.Equals(x.GetProperty("displayName").GetString(), listName, StringComparison.OrdinalIgnoreCase));
        if (match.ValueKind == JsonValueKind.Undefined && createIfMissing)
        {
            using var create = new HttpRequestMessage(HttpMethod.Post, "me/todo/lists");
            create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            create.Content = JsonContent.Create(new { displayName = listName });
            using var created = await Http.SendAsync(create, cancellationToken);
            await EnsureSuccessAsync(created, cancellationToken);
            using var result = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken));
            return result.RootElement.GetProperty("id").GetString()!;
        }
        if (match.ValueKind == JsonValueKind.Undefined) throw new InvalidOperationException($"Microsoft To Do 中不存在清单“{listName}”，请检查清单名称。");
        return match.ValueKind == JsonValueKind.Undefined ? throw new InvalidOperationException("Microsoft To Do 中没有可用清单。") : match.GetProperty("id").GetString()!;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new HttpRequestException($"Microsoft Graph 返回 {(int)response.StatusCode}：{body[..Math.Min(body.Length, 400)]}");
    }
}

public sealed class TodoAuthorizationRequiredException(string message, Exception? innerException = null) : InvalidOperationException(message, innerException);

public sealed record CreatedTodoTask(string TaskId, string ListId, DateTimeOffset? LastModifiedAt);
public sealed record TodoTaskState(string Status, DateTimeOffset? LastModifiedAt);
public sealed record TodoTaskSyncResult(string ListId, IReadOnlyDictionary<string, TodoTaskState> Tasks);

internal static class MsalTokenCache
{
    private static readonly object Gate = new();

    public static void Bind(ITokenCache cache, string clientId)
    {
        var folder = WorkspaceProfile.Directory;
        var path = Path.Combine(folder, $"msal-{clientId}.bin");
        cache.SetBeforeAccess(args =>
        {
            lock (Gate)
            {
                if (!File.Exists(path)) return;
                var encrypted = File.ReadAllBytes(path);
                var plain = System.Security.Cryptography.ProtectedData.Unprotect(encrypted, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                args.TokenCache.DeserializeMsalV3(plain);
            }
        });
        cache.SetAfterAccess(args =>
        {
            if (!args.HasStateChanged) return;
            lock (Gate)
            {
                Directory.CreateDirectory(folder);
                var plain = args.TokenCache.SerializeMsalV3();
                var encrypted = System.Security.Cryptography.ProtectedData.Protect(plain, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path + ".tmp", encrypted);
                File.Move(path + ".tmp", path, overwrite: true);
            }
        });
    }
}
