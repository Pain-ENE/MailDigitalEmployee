using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public interface IRemoteTodoGateway
{
    Task<RemoteTodoSnapshot> ReadAsync(CancellationToken ct);
    Task<RemoteTodoTask> CreateAsync(string listId,LocalTodoTask task,CancellationToken ct);
    Task<RemoteTodoTask> UpdateAsync(string listId,RemoteTodoTask before,LocalTodoTask task,CancellationToken ct);
    Task DeleteAsync(string listId,RemoteTodoTask before,CancellationToken ct);
}

public sealed class LocalTodoSync(LocalTodoStore store)
{
    private readonly SemaphoreSlim _gate=new(1,1);
    public async Task<int> RunAsync(TodoWorkspaceMode mode,Func<IRemoteTodoGateway> gatewayFactory,CancellationToken ct)
    {
        if(mode!=TodoWorkspaceMode.Microsoft) return 0; // Factory must not even be evaluated in intranet mode.
        await _gate.WaitAsync(ct);
        try
        {
            var gateway=gatewayFactory(); var snapshot=await gateway.ReadAsync(ct);
            var local=await store.ReadAsync(); var changed=0;
            foreach(var task in local.Where(x=>x.CloudEnabled && x.ReportKey is null))
            {
                ct.ThrowIfCancellationRequested(); var version=task.UpdatedAt;
                if(task.RemoteScope is not null && task.RemoteScope!=snapshot.Scope) { task.SyncError="账号或清单已改变；此任务不会同步到新的目标。"; await store.CommitSyncAsync(task,version,false); continue; }
                var remote=snapshot.Tasks.FirstOrDefault(x=>x.Id==task.RemoteId || x.ClientMarker==task.Id);
                if(remote is not null && task.RemoteId is null) { Bind(task,remote,snapshot); task.CreateUncertain=false; }
                if(task.RemoteId is not null && remote is null)
                {
                    task.RemoteMissing=true;
                    if(task.DeletedAt is not null) { task.NeedsPush=false; task.CloudEnabled=false; }
                    else { task.CloudEnabled=false; task.NeedsPush=false; task.SyncError="云端任务已删除或移出清单，已保留本机副本。"; }
                    await store.CommitSyncAsync(task,version,false); changed++; continue;
                }
                try
                {
                    if(task.NeedsPush)
                    {
                        if(remote is not null && task.RemoteFingerprint!=remote.Fingerprint)
                        { task.ConflictCopy=remote; task.SyncError="本机与云端都有修改，请选择保留版本。"; await store.CommitSyncAsync(task,version,false,remote); continue; }
                        if(task.DeletedAt is not null)
                        {
                            if(remote is not null) await gateway.DeleteAsync(snapshot.ListId,remote,ct);
                            task.NeedsPush=false; task.CloudEnabled=false;task.RemoteMissing=true; task.SyncError="";
                            await store.CommitSyncAsync(task,version,true); changed++; continue;
                        }
                        if(remote is null && task.CreateUncertain) { task.SyncError="上次创建结果不确定，已暂停再次创建，请先检查微软清单。"; await store.CommitSyncAsync(task,version,false); continue; }
                        if(remote is null)
                        {
                            var allowed=false;
                            await store.MutateAsync(tasks=>{var latest=tasks.Single(x=>x.Id==task.Id);if(latest.CloudEnabled&&latest.DeletedAt is null){latest.CreateUncertain=true;latest.RemoteScope=snapshot.Scope;latest.RemoteListId=snapshot.ListId;allowed=true;}});
                            if(!allowed)continue;
                            task.CreateUncertain=true;task.RemoteScope=snapshot.Scope;task.RemoteListId=snapshot.ListId;
                        }
                        var saved=remote is null ? await gateway.CreateAsync(snapshot.ListId,task,ct) : await gateway.UpdateAsync(snapshot.ListId,remote,task,ct);
                        Bind(task,saved,snapshot); task.NeedsPush=false; task.CreateUncertain=false; task.SyncError=""; task.ConflictCopy=null;
                        await store.CommitSyncAsync(task,version,true); changed++;
                    }
                    else if(remote is not null)
                    {
                        var different=task.RemoteFingerprint!=remote.Fingerprint || task.RemoteScope is null;
                        ApplyRemote(task,remote); Bind(task,remote,snapshot); task.SyncError="";
                        if(different) { await store.CommitSyncAsync(task,version,false,remote); changed++; }
                    }
                }
                catch(OperationCanceledException) { throw; }
                catch(Exception) { task.SyncError=task.CreateUncertain ? "创建结果未确认，请检查微软清单后再操作。" : "同步未完成，本机修改已保留。"; await store.CommitSyncAsync(task,version,false); }
            }
            var known=await store.ReadAsync();
            var missing=snapshot.Tasks.Where(remote=>!known.Any(x=>x.RemoteId==remote.Id&&(x.RemoteScope is null||x.RemoteScope==snapshot.Scope)||x.Id==remote.ClientMarker)).ToList();
            if(missing.Count>0)await store.MutateAsync(tasks=>
            {
                ct.ThrowIfCancellationRequested();
                foreach(var remote in missing)
                {
                    if(tasks.Any(x=>x.RemoteId==remote.Id && (x.RemoteScope is null || x.RemoteScope==snapshot.Scope) || x.Id==remote.ClientMarker)) continue;
                    var task=new LocalTodoTask { IsTest=WorkspaceProfile.IsDemonstration, CloudEnabled=true }; ApplyRemote(task,remote); Bind(task,remote,snapshot); tasks.Add(task); changed++;
                }
            });
            return changed;
        }
        finally { _gate.Release(); }
    }
    private static void Bind(LocalTodoTask task,RemoteTodoTask remote,RemoteTodoSnapshot snapshot) { task.RemoteId=remote.Id; task.RemoteScope=snapshot.Scope; task.RemoteListId=snapshot.ListId; task.RemoteFingerprint=remote.Fingerprint; task.RemoteMissing=false; }
    public static void ApplyRemote(LocalTodoTask task,RemoteTodoTask remote) { task.Title=remote.Title; task.Notes=remote.Notes; ChatTaskInbox.ChangeDueDate(task,remote.DueDate); task.Priority=remote.Priority; task.CompletedAt=remote.CompletedAt; task.RemoteFingerprint=remote.Fingerprint; task.ConflictCopy=null; }
}
