using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class GraphTodoGateway(Func<CancellationToken,Task<(string Token,string Account)>> tokenProvider,string clientId,string listName,HttpClient? http=null) : IRemoteTodoGateway
{
    private static readonly HttpClient DefaultHttp=new() { BaseAddress=new Uri("https://graph.microsoft.com/v1.0/"),Timeout=TimeSpan.FromSeconds(45) };
    private readonly HttpClient _http=http??DefaultHttp;
    private string? _token;
    private async Task<JsonDocument> SendAsync(HttpMethod method,string url,object? body,CancellationToken ct,string? etag=null)
    {
        if(Uri.TryCreate(url,UriKind.Absolute,out var absolute) && (absolute.Scheme!="https" || absolute.Host!="graph.microsoft.com" || !absolute.AbsolutePath.StartsWith("/v1.0/",StringComparison.Ordinal))) throw new InvalidOperationException("已阻止不可信的微软分页地址。");
        using var request=new HttpRequestMessage(method,url); request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",_token);
        if(etag is not null) request.Headers.TryAddWithoutValidation("If-Match",etag);
        if(body is not null) request.Content=JsonContent.Create(body);
        using var response=await _http.SendAsync(request,ct);
        if(method==HttpMethod.Delete && response.StatusCode==System.Net.HttpStatusCode.NotFound) return JsonDocument.Parse("{}");
        if(!response.IsSuccessStatusCode) throw new HttpRequestException($"Microsoft To Do 同步返回 {(int)response.StatusCode}。",null,response.StatusCode);
        var text=await response.Content.ReadAsStringAsync(ct); return JsonDocument.Parse(string.IsNullOrWhiteSpace(text)?"{}":text);
    }
    private async Task<List<JsonElement>> ReadPagesAsync(string url,CancellationToken ct)
    {
        var list=new List<JsonElement>(); var visited=new HashSet<string>(); string? next=url;
        while(!string.IsNullOrEmpty(next))
        {
            if(!visited.Add(next)) throw new InvalidOperationException("微软分页重复，已停止同步。");
            using var json=await SendAsync(HttpMethod.Get,next,null,ct);
            list.AddRange(json.RootElement.GetProperty("value").EnumerateArray().Select(x=>x.Clone()));
            next=json.RootElement.TryGetProperty("@odata.nextLink",out var link)?link.GetString():null;
        }
        return list;
    }
    public async Task<RemoteTodoSnapshot> ReadAsync(CancellationToken ct)
    {
        var auth=await tokenProvider(ct); _token=auth.Token;
        var lists=await ReadPagesAsync("me/todo/lists",ct);
        var destination = WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestListName : listName;
        var target=lists.FirstOrDefault(x=>string.Equals(x.GetProperty("displayName").GetString(),destination,StringComparison.OrdinalIgnoreCase));
        string listId;
        if(target.ValueKind==JsonValueKind.Undefined)
        { using var created=await SendAsync(HttpMethod.Post,"me/todo/lists",new {displayName=destination},ct); listId=created.RootElement.GetProperty("id").GetString()!; }
        else listId=target.GetProperty("id").GetString()!;
        var scope=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId+"|"+auth.Account+"|"+listId)));
        var tasks=await ReadPagesAsync($"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks",ct);
        return new RemoteTodoSnapshot(scope,listId,tasks.Select(Parse).Where(task => !WorkspaceProfile.IsDemonstration ||
            task.Title.StartsWith(WorkspaceProfile.TestPrefix, StringComparison.Ordinal) &&
            task.Notes.Contains(WorkspaceProfile.RemoteMarker, StringComparison.Ordinal)).ToList());
    }
    public static RemoteTodoTask Parse(JsonElement item)
    {
        static string Text(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
        var body=item.TryGetProperty("body",out var b)?Text(b,"content"):"";
        var marker=Regex.Match(body,@"\[MailDigitalEmployee.Task:([a-zA-Z0-9-]+)\]");
        var notes=marker.Success?body.Remove(marker.Index,marker.Length).Trim():body;
        if(b.ValueKind==JsonValueKind.Object && Text(b,"contentType").Equals("html",StringComparison.OrdinalIgnoreCase)) notes=ImapMailService.HtmlToText(notes);
        DateTime? due=null; DateTimeOffset? completed=null;
        if(item.TryGetProperty("dueDateTime",out var d)&&d.ValueKind==JsonValueKind.Object&&DateTime.TryParse(Text(d,"dateTime"),out var day)) due=day.Date;
        if(Text(item,"status")=="completed")
        {
            if(item.TryGetProperty("completedDateTime",out var c)&&c.ValueKind==JsonValueKind.Object&&DateTime.TryParse(Text(c,"dateTime"),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var done))
            {
                var raw=Text(c,"dateTime");
                if(Regex.IsMatch(raw,@"(?:Z|[+-]\d{2}:\d{2})$",RegexOptions.IgnoreCase)&&DateTimeOffset.TryParse(raw,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var offset))completed=offset;
                else { var zone=TimeZoneInfo.FindSystemTimeZoneById(Text(c,"timeZone") is {Length:>0} z?z:"UTC"); completed=new DateTimeOffset(DateTime.SpecifyKind(done,DateTimeKind.Unspecified),zone.GetUtcOffset(done)); }
            }
            else completed=DateTimeOffset.UnixEpoch;
        }
        var priority=Text(item,"importance") switch {"high"=>"高","low"=>"低",_=>"中"};
        var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {title=Text(item,"title"),notes,due,priority,completed,modified=Text(item,"lastModifiedDateTime"),etag=Text(item,"@odata.etag")})));
        return new RemoteTodoTask(Text(item,"id"),Text(item,"title"),notes,due,priority,completed,fingerprint,Text(item,"@odata.etag") is {Length:>0} etag?etag:null,marker.Success?marker.Groups[1].Value:null);
    }
    private static object Payload(LocalTodoTask task)=>new {
        title=WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestTitle(task.Title) : task.Title,
        body=new {contentType="html",content=System.Net.WebUtility.HtmlEncode(task.Notes).Replace("\n","<br>")+"<br><br>[MailDigitalEmployee.Task:"+task.Id+"]" + (WorkspaceProfile.IsDemonstration ? "<br>" + WorkspaceProfile.RemoteMarker : "")},
        importance=task.Priority=="高"?"high":task.Priority=="低"?"low":"normal", status=task.IsCompleted?"completed":"notStarted",
        dueDateTime=task.DueDate is null?null:new {dateTime=task.DueDate.Value.ToString("yyyy-MM-ddT17:00:00"),timeZone="China Standard Time"} };
    public async Task<RemoteTodoTask> CreateAsync(string listId,LocalTodoTask task,CancellationToken ct)
    { WorkspaceProfile.RequireTest(task.IsTest); using var json=await SendAsync(HttpMethod.Post,$"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks",Payload(task),ct); return Parse(json.RootElement); }
    public async Task<RemoteTodoTask> UpdateAsync(string listId,RemoteTodoTask before,LocalTodoTask task,CancellationToken ct)
    { WorkspaceProfile.RequireTest(task.IsTest); using var json=await SendAsync(HttpMethod.Patch,$"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(before.Id)}",Payload(task),ct,before.ETag); return Parse(json.RootElement); }
    public async Task DeleteAsync(string listId,RemoteTodoTask before,CancellationToken ct)
    { using var json=await SendAsync(HttpMethod.Delete,$"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(before.Id)}",null,ct,before.ETag); }
}
