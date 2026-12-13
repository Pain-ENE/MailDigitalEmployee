using System.Net;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

static class LocalTodoTests
{
    private static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    public static async Task RunAsync()
    {
        var folder=Path.Combine(Path.GetTempPath(),"MailDigitalEmployee-local-tests-"+Guid.NewGuid().ToString("N"));
        var store=new LocalTodoStore(folder);var engine=new LocalTodoSync(store);var remote=new FakeTasks();
        Check(AppSettings.CreateDefault().TaskMode==TodoWorkspaceMode.LocalOnly&&new AppSettings().TaskMode==TodoWorkspaceMode.Microsoft,"新安装/旧配置模式兼容错误。");
        var configStore=new SecureSettingsStore(Path.Combine(folder,"mode-config"));var localConfig=AppSettings.CreateDefault();await configStore.SaveAsync(localConfig);Check((await configStore.LoadAsync()).TaskMode==TodoWorkspaceMode.LocalOnly,"本机模式未持久化。");
        Check((await configStore.LoadAsync()).Appearance == AppearancePreference.System, "默认外观未跟随系统。");
        localConfig.Appearance = AppearancePreference.Dark;
        await configStore.SaveAsync(localConfig);
        Check(await configStore.LoadAsync() is { TaskMode: TodoWorkspaceMode.LocalOnly, Appearance: AppearancePreference.Dark }, "深色外观或本机待办模式未保留。");
        localConfig.TaskMode=TodoWorkspaceMode.Microsoft;await configStore.SaveAsync(localConfig);Check((await configStore.LoadAsync()).TaskMode==TodoWorkspaceMode.Microsoft,"微软模式未持久化。");
        var bulkStore=new LocalTodoStore(Path.Combine(folder,"bulk-opt-in"));
        await bulkStore.MutateAsync(tasks=>tasks.AddRange([
            new(){Id="pending",Title="本机待完成"},new(){Id="done",Title="已完成",CompletedAt=DateTimeOffset.UtcNow},
            new(){Id="deleted",Title="已删除",DeletedAt=DateTimeOffset.UtcNow},new(){Id="report",Title="工作总结",ReportKey="week"},
            new(){Id="shared",Title="已共享",CloudEnabled=true}]));
        await bulkStore.EnablePendingCloudAsync();var bulk=await bulkStore.ReadAsync();
        Check(bulk.Single(x=>x.Id=="pending") is {CloudEnabled:true,NeedsPush:true},"显式推送未标记待完成任务。");
        Check(bulk.Where(x=>x.Id is "done" or "deleted" or "report").All(x=>!x.CloudEnabled),"批量推送越过已完成/删除/总结范围。");
        await new LocalTodoSync(bulkStore).RunAsync(TodoWorkspaceMode.LocalOnly,()=>throw new Exception("本机模式上传了待推送任务"),CancellationToken.None);
        using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();try{await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>throw new Exception("取消后仍构造微软服务"),cancelled.Token);throw new Exception("已取消同步未退出。");}catch(OperationCanceledException){}}
        var privateTask=new LocalTodoTask{Title="private-local-title",Notes="private-note"};await store.SaveAsync(privateTask);
        await engine.RunAsync(TodoWorkspaceMode.LocalOnly,()=>throw new Exception("内网不应创建微软服务"),CancellationToken.None);
        Check((await new LocalTodoStore(folder).ReadAsync()).Single().Title==privateTask.Title,"待办未持久化。");
        Check(!Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(folder,"tasks.bin"))).Contains("private-local-title"),"本机待办未加密。");
        remote.Tasks.Add(new("remote1","来自微软","notes",new DateTime(2026,10,21),"高",null,"v1"));
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check((await store.ReadAsync()).Count==2&&remote.Creates==0,"导入或本机任务隐私默认错误。");
        privateTask.CloudEnabled=true;privateTask.NeedsPush=true;await store.SaveAsync(privateTask);
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        var sent=(await store.ReadAsync()).Single(x=>x.Id==privateTask.Id);
        Check(sent.RemoteId is not null&&!sent.NeedsPush&&remote.Creates==1,"首次创建没有回写关联。");
        var fromCloud=(await store.ReadAsync()).Single(x=>x.RemoteId=="remote1");
        remote.Tasks[0]=remote.Tasks[0] with {Title="微软修改",CompletedAt=DateTimeOffset.UtcNow,Fingerprint="v2"};
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        fromCloud=(await store.ReadAsync()).Single(x=>x.RemoteId=="remote1");
        Check(fromCloud.IsCompleted&&fromCloud.Title=="微软修改","云端完成与内容未回写。");
        Check(fromCloud.UpdatedAt!=privateTask.UpdatedAt,"同步未更新本机版本。");
        fromCloud.Title="本机修改";fromCloud.CompletedAt=null;fromCloud.NeedsPush=true;fromCloud.UpdatedAt=DateTimeOffset.UtcNow;await store.SaveAsync(fromCloud);
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check(remote.Updates==1&&remote.Tasks[0].Title=="本机修改"&&remote.Tasks[0].CompletedAt is null,"本机编辑/恢复未推送。");
        fromCloud=(await store.ReadAsync()).Single(x=>x.RemoteId=="remote1");fromCloud.Notes="离线编辑";fromCloud.NeedsPush=true;fromCloud.UpdatedAt=DateTimeOffset.UtcNow;await store.SaveAsync(fromCloud);
        remote.Tasks[0]=remote.Tasks[0] with {Notes="云端另有编辑",Fingerprint="conflict"};
        var before=remote.Updates;await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        var conflict=(await store.ReadAsync()).Single(x=>x.RemoteId=="remote1");
        Check(conflict.ConflictCopy is not null&&conflict.Notes=="离线编辑"&&remote.Updates==before,"冲突覆盖本机或云端数据。");
        conflict.RemoteFingerprint=conflict.ConflictCopy!.Fingerprint;conflict.ConflictCopy=null;await store.SaveAsync(conflict);
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);Check(remote.Updates==before+1,"明确选择本机版本后未同步。");
        var writes=remote.Creates+remote.Updates+remote.Deletes;remote.Scope="another-account";
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check(remote.Creates+remote.Updates+remote.Deletes==writes,"错误账号发生写入。");remote.Scope="account-A";
        var deleting=(await store.ReadAsync()).Single(x=>x.RemoteId=="remote1"&&x.RemoteScope=="account-A");deleting.DeletedAt=DateTimeOffset.UtcNow;deleting.NeedsPush=true;await store.SaveAsync(deleting);
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);Check(remote.Deletes==1&&!remote.Tasks.Any(x=>x.Id=="remote1"),"删除未同步。");
        var tombstone=(await store.ReadAsync()).Single(x=>x.RemoteId=="remote1"&&x.RemoteScope=="account-A");Check(tombstone.DeletedAt is not null&&!tombstone.CloudEnabled,"删除墓碑未保留。");tombstone.DeletedAt=null;await store.SaveAsync(tombstone);
        Check((await store.ReadAsync()).Any(x=>x.Id==tombstone.Id&&x.DeletedAt is null),"最近删除恢复失败。");
        remote.Tasks.RemoveAll(x=>x.Id==sent.RemoteId);await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check((await store.ReadAsync()).Single(x=>x.Id==sent.Id).CloudEnabled==false,"云端删除未保留本机副本。");
        var recreate=(await store.ReadAsync()).Single(x=>x.Id==sent.Id);recreate.PrepareCloudRecreate();recreate.CloudEnabled=true;recreate.NeedsPush=true;await store.SaveAsync(recreate);
        var createsBefore=remote.Creates;await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check(remote.Creates==createsBefore+1&&(await store.ReadAsync()).Single(x=>x.Id==sent.Id).RemoteId!=sent.RemoteId,"明确重新分享已删除副本失败。");

        var uncertain=new LocalTodoTask{Title="网络中断创建",CloudEnabled=true,NeedsPush=true};await store.SaveAsync(uncertain);remote.FailCreate=true;
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);var calls=remote.Creates;
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check(remote.Creates==calls&&(await store.ReadAsync()).Single(x=>x.Id==uncertain.Id).CreateUncertain,"不确定创建被自动重复执行。");
        remote.FailCreate=false;remote.Tasks.Add(new("recovered",uncertain.Title,"",null,"中",null,"recovery",ClientMarker:uncertain.Id));
        await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check(remote.Creates==calls&&(await store.ReadAsync()).Single(x=>x.Id==uncertain.Id).RemoteId=="recovered","请求标记没有恢复关联。");

        var race=new LocalTodoTask{Title="创建时旧标题",CloudEnabled=true,NeedsPush=true};await store.SaveAsync(race);
        remote.BlockCreate=new(TaskCreationOptions.RunContinuationsAsynchronously);remote.CreateEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var sync=engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);await remote.CreateEntered.Task;
        await store.MutateAsync(tasks=>{var task=tasks.Single(x=>x.Id==race.Id);task.Title="并发编辑新标题";task.UpdatedAt=DateTimeOffset.UtcNow;task.NeedsPush=true;});
        remote.BlockCreate.SetResult();await sync;
        var raceSaved=(await store.ReadAsync()).Single(x=>x.Id==race.Id);Check(raceSaved.Title=="并发编辑新标题"&&raceSaved.NeedsPush&&raceSaved.RemoteId is not null,"HTTP进行时覆盖了本机新修改。");
        remote.BlockCreate=null;await engine.RunAsync(TodoWorkspaceMode.Microsoft,()=>remote,CancellationToken.None);
        Check(remote.Tasks.Single(x=>x.Id==raceSaved.RemoteId).Title=="并发编辑新标题","并发新修改没有继续同步。");

        var old=new ActionItem{MessageId="old-mail",SuggestedTitle="历史已同步",Status=ActionItemStatus.Synced,TodoTaskId="legacy"};await store.MigrateAsync([old]);await store.MigrateAsync([old]);
        Check((await store.ReadAsync()).Count(x=>x.SourceMessageId==old.MessageId)==1,"历史迁移重复。");
        var oldCompleted=LocalTodoStore.FromMail(new ActionItem{Status=ActionItemStatus.Completed},false);Check(oldCompleted.CompletedAt==DateTimeOffset.UnixEpoch,"未知旧完成日期被错误统计为今天。");
        Check(LocalTodoStore.FromMail(new ActionItem{Subject="培训",Summary="10月22日14:00，三楼会议室",Body="培训正文"},false).Notes.Contains("三楼会议室"),"邮件转待办丢失AI正文摘要。");
        await store.MutateAsync(tasks=>{for(var i=0;i<510;i++)tasks.Add(new LocalTodoTask{Title="批量"+i});});Check((await store.ReadAsync()).Count>500,"本机任务受邮件500条限制。");
        await GraphChecks();
        var corrupted=Path.Combine(folder,"corrupt");Directory.CreateDirectory(corrupted);await File.WriteAllBytesAsync(Path.Combine(corrupted,"tasks.bin"),[1,2,3]);
        try{await new LocalTodoStore(corrupted).SaveAsync(new(){Title="不应覆盖"});throw new Exception("损坏数据未阻止写入。");}catch(System.Security.Cryptography.CryptographicException){}
        Check((await File.ReadAllBytesAsync(Path.Combine(corrupted,"tasks.bin"))).SequenceEqual(new byte[]{1,2,3}),"损坏记录被覆盖。");
        Console.WriteLine("1.6 本机优先待办通过：内网零微软服务、加密持久化、双向编辑/完成、冲突保护、范围隔离、删除恢复、不确定创建暂停/标记恢复、并发编辑保留、迁移和500+条记录。");
    }
    private static async Task GraphChecks()
    {
        using(var json=JsonDocument.Parse("{\"id\":\"z\",\"status\":\"completed\",\"completedDateTime\":{\"dateTime\":\"2026-10-20T09:00:00Z\",\"timeZone\":\"UTC\"}}"))Check(GraphTodoGateway.Parse(json.RootElement).CompletedAt==new DateTimeOffset(2026,10,20,9,0,0,TimeSpan.Zero),"UTC完成时间转换错误。");
        var handler=new GraphHandler();using var http=new HttpClient(handler){BaseAddress=new Uri("https://graph.microsoft.com/v1.0/")};
        handler.Bodies.Enqueue("{\"value\":[],\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/me/todo/lists?page=2\"}");
        handler.Bodies.Enqueue("{\"value\":[{\"id\":\"list\",\"displayName\":\"Work\"}]}");
        handler.Bodies.Enqueue("{\"value\":[{\"id\":\"task\",\"title\":\"培训\",\"importance\":\"high\",\"status\":\"notStarted\",\"body\":{\"contentType\":\"html\",\"content\":\"时间&lt;地点<br>[MailDigitalEmployee.Task:abc]\"},\"@odata.etag\":\"v1\"}]}");
        var gateway=new GraphTodoGateway(_=>Task.FromResult(("fake-token","fake-account")),"client","work",http);
        var snapshot=await gateway.ReadAsync(CancellationToken.None);Check(snapshot.Tasks.Single().Notes.Contains("时间<地点")&&snapshot.Tasks[0].ClientMarker=="abc"&&handler.Requests.Count==3,"微软分页/HTML/标记解析失败。");
        handler.Bodies.Enqueue("{\"id\":\"task\",\"title\":\"updated\",\"status\":\"completed\"}");
        await gateway.UpdateAsync("list",snapshot.Tasks[0],new LocalTodoTask{Title="updated",CompletedAt=DateTimeOffset.UtcNow},CancellationToken.None);
        Check(handler.LastMethod==HttpMethod.Patch&&handler.LastETag=="v1"&&handler.LastBody.Contains("\"dueDateTime\":null")&&handler.LastBody.Contains("completed"),"微软更新/清空日期/版本头错误。");
        handler.Code=HttpStatusCode.NotFound;handler.Bodies.Enqueue("{}");await gateway.DeleteAsync("list",snapshot.Tasks[0],CancellationToken.None);
        handler.Code=HttpStatusCode.OK;handler.Bodies.Enqueue("{\"value\":[],\"@odata.nextLink\":\"https://evil.example.test/token\"}");
        var count=handler.Requests.Count;try{await gateway.ReadAsync(CancellationToken.None);throw new Exception("恶意分页未阻止。");}catch(InvalidOperationException ex)when(ex.Message.Contains("分页地址")){}
        Check(handler.Requests.Count==count+1,"令牌发往非微软地址。");
        Console.WriteLine("Graph 协议模拟通过：分页、大小写清单匹配、HTML、关联标记、PATCH、ETag、清空日期、404删除和不可信分页阻止。");
    }
    sealed class FakeTasks:IRemoteTodoGateway
    {
        public List<RemoteTodoTask> Tasks=[];public string Scope="account-A";public int Creates,Updates,Deletes;public bool FailCreate;
        public TaskCompletionSource? BlockCreate,CreateEntered;
        public Task<RemoteTodoSnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new RemoteTodoSnapshot(Scope,"list",Tasks.ToList()));
        public async Task<RemoteTodoTask> CreateAsync(string list,LocalTodoTask t,CancellationToken ct){Creates++;if(FailCreate)throw new HttpRequestException();CreateEntered?.TrySetResult();if(BlockCreate is not null)await BlockCreate.Task;var r=new RemoteTodoTask("new"+Creates,t.Title,t.Notes,t.DueDate,t.Priority,t.CompletedAt,Guid.NewGuid().ToString(),ClientMarker:t.Id);Tasks.Add(r);return r;}
        public Task<RemoteTodoTask> UpdateAsync(string list,RemoteTodoTask before,LocalTodoTask t,CancellationToken ct){Updates++;var r=before with{Title=t.Title,Notes=t.Notes,DueDate=t.DueDate,Priority=t.Priority,CompletedAt=t.CompletedAt,Fingerprint=Guid.NewGuid().ToString()};Tasks[Tasks.FindIndex(x=>x.Id==before.Id)]=r;return Task.FromResult(r);}
        public Task DeleteAsync(string list,RemoteTodoTask before,CancellationToken ct){Deletes++;Tasks.RemoveAll(x=>x.Id==before.Id);return Task.CompletedTask;}
    }
    sealed class GraphHandler:HttpMessageHandler
    {
        public Queue<string> Bodies=[];public List<string> Requests=[];public string LastBody="",LastETag="";public HttpMethod? LastMethod;public HttpStatusCode Code=HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Requests.Add(request.RequestUri!.ToString());LastMethod=request.Method;LastETag=request.Headers.TryGetValues("If-Match",out var tags)?tags.Single():"";LastBody=request.Content is null?"":await request.Content.ReadAsStringAsync(ct);return new HttpResponseMessage(Code){Content=new StringContent(Bodies.Dequeue())};}
    }
}
