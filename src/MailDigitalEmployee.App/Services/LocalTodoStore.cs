using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class LocalTodoStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1,1);
    private static readonly byte[] Entropy = "MailDigitalEmployee.LocalTasks.v1"u8.ToArray();
    public LocalTodoStore(string? folder = null) => _path = Path.Combine(folder ?? WorkspaceProfile.Directory,"tasks.bin");
    public async Task<List<LocalTodoTask>> ReadAsync()
    {
        await _gate.WaitAsync(); try { return await ReadCoreAsync(); } finally { _gate.Release(); }
    }
    public async Task MutateAsync(Action<List<LocalTodoTask>> mutation)
    {
        await _gate.WaitAsync();
        try
        {
            var tasks = await ReadCoreAsync(); mutation(tasks);
            if (WorkspaceProfile.IsDemonstration)
            {
                foreach (var task in tasks)
                {
                    WorkspaceProfile.RequireTest(task.IsTest);
                    task.Title = WorkspaceProfile.TestTitle(task.Title);
                }
            }
            if (tasks.Select(x=>x.Id).Distinct().Count()!=tasks.Count) throw new InvalidDataException("待办标识重复，已停止保存。");
            var data=await Task.Run(()=>ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tasks),Entropy,DataProtectionScope.CurrentUser));
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllBytesAsync(_path+".tmp",data); File.Move(_path+".tmp",_path,true);
        }
        finally { _gate.Release(); }
    }
    public Task SaveAsync(LocalTodoTask task) => MutateAsync(tasks => { tasks.RemoveAll(x=>x.Id==task.Id); tasks.Add(task); });
    public static bool CanSharePending(LocalTodoTask task) => !task.CloudEnabled && !task.IsCompleted && task.DeletedAt is null && task.ReportKey is null;
    public Task EnablePendingCloudAsync() => MutateAsync(tasks =>
    {
        foreach(var task in tasks.Where(CanSharePending))
        {
            task.PrepareCloudRecreate();task.CloudEnabled=true;task.NeedsPush=true;task.UpdatedAt=DateTimeOffset.UtcNow;
        }
    });
    public Task CommitSyncAsync(LocalTodoTask task,DateTimeOffset expected,bool wroteRemote,RemoteTodoTask? incoming=null) => MutateAsync(tasks =>
    {
        var current=tasks.FirstOrDefault(x=>x.Id==task.Id);
        if(current is null || current.UpdatedAt==expected)
        {
            task.AddedToOutlookCalendarAt = current?.AddedToOutlookCalendarAt ?? task.AddedToOutlookCalendarAt;
            if (current is not null && current.ReminderAt == task.ReminderAt) task.ReminderShown = current.ReminderShown;
            task.UpdatedAt=DateTimeOffset.UtcNow; tasks.RemoveAll(x=>x.Id==task.Id); tasks.Add(task); return;
        }
        // Editing stays available during HTTP requests. Never replace a newer local edit.
        if(wroteRemote) { current.RemoteId=task.RemoteId; current.RemoteScope=task.RemoteScope; current.RemoteListId=task.RemoteListId; current.RemoteFingerprint=task.RemoteFingerprint; current.CreateUncertain=false; current.NeedsPush=current.CloudEnabled; }
        else if(incoming is not null) { current.ConflictCopy=incoming; current.SyncError="本机与云端都有修改，请选择保留版本。"; }
    });
    private async Task<List<LocalTodoTask>> ReadCoreAsync()
    {
        if (!File.Exists(_path)) return [];
        // Do not silently overwrite an unreadable task database with an empty list.
        var encrypted=await File.ReadAllBytesAsync(_path);
        var tasks = await Task.Run(()=>JsonSerializer.Deserialize<List<LocalTodoTask>>(ProtectedData.Unprotect(encrypted,Entropy,DataProtectionScope.CurrentUser)) ?? throw new InvalidDataException("待办记录无法读取，已停止写入。"));
        return WorkspaceProfile.IsDemonstration ? tasks.Where(task => task.IsTest).ToList() : tasks;
    }
    public Task MigrateAsync(IEnumerable<ActionItem> items) => MutateAsync(tasks =>
    {
        foreach(var item in items.Where(x=>!x.IsDemo && x.Status is ActionItemStatus.Synced or ActionItemStatus.LocalPending or ActionItemStatus.Completed))
        {
            if(tasks.Any(x=>x.SourceMessageId==item.MessageId || item.TodoTaskId is not null && x.RemoteId==item.TodoTaskId)) continue;
            tasks.Add(FromMail(item,item.Status==ActionItemStatus.Synced || item.TodoTaskId is not null));
        }
    });
    public static LocalTodoTask FromMail(ActionItem item,bool cloud) => new() {
        IsTest=item.IsTest, Title=item.SuggestedTitle, Notes=item.Status == ActionItemStatus.Unanalyzed ? $"来源邮件：{item.Subject}" : MicrosoftTodoService.BuildTaskBody(item), DueDate=item.DueDate, Priority=item.Priority,
        SourceMessageId=item.MessageId, CreatedAt=item.ReceivedAt, CompletedAt=item.Status==ActionItemStatus.Completed?item.TodoLastModifiedAt??DateTimeOffset.UnixEpoch:null,
        CloudEnabled=cloud, RemoteId=item.TodoTaskId, RemoteListId=item.TodoListId, NeedsPush=cloud&&item.TodoTaskId is null };
}
