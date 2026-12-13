using System.Text;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

static class MarkdownReportTests
{
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static async Task RunAsync()
    {
        var root=Path.Combine(Path.GetTempPath(),"MailDigitalEmployee-md-tests-"+Guid.NewGuid().ToString("N"));
        var store=new LocalTodoStore(Path.Combine(root,"encrypted"));
        var output=Path.Combine(root,"reports");var service=new MarkdownReportService(store,output);
        var settings=new WorkSummarySettings{QuarterlyEnabled=true,YearlyEnabled=true};
        var now=new DateTime(2026,10,23,18,0,0);
        await store.MutateAsync(tasks=>tasks.AddRange([
            new(){Id="done",Title="完成培训 [材料](https://example.test)\n# 标题",CompletedAt=new DateTimeOffset(2026,10,20,17,0,0,TimeSpan.FromHours(8))},
            new(){Id="pending",Title="反馈业务材料",DueDate=new DateTime(2026,10,22)},
            new(){Id="today",Title="今日确认",DueDate=now.Date},
            new(){Id="deleted",Title="不应出现的删除项",DeletedAt=DateTimeOffset.UtcNow},
            new(){Id="old",Title="不计入本周的完成项",CompletedAt=new DateTimeOffset(2026,9,1,17,0,0,TimeSpan.FromHours(8))}
        ]));
        var first=await service.GenerateAsync(settings,now,true,CancellationToken.None);
        var reports=(await store.ReadAsync()).Where(x=>x.ReportKey is not null).ToList();
        Check(first.Generated==4&&first.Exported==4&&first.Warnings.Count==0&&reports.Count==4,"四类总结生成失败。");
        Check(reports.All(x=>!x.CloudEnabled&&!x.NeedsPush&&!x.CanToggleCompletion),"总结仍作为云端待办处理。");
        var weekly=reports.Single(x=>x.ReportKey!.StartsWith("Weekly"));
        var bytes=await File.ReadAllBytesAsync(weekly.ReportFilePath!);var text=Encoding.UTF8.GetString(bytes);
        Check(!(bytes.Length>2&&bytes[0]==0xEF&&bytes[1]==0xBB)&&text.StartsWith("# ")&&text.Contains("## 本周期已完成")&&text.Contains("- [x]")&&text.Contains("- [ ]"),"Markdown结构或UTF8编码错误。");
        Check(text.Contains("已逾期")&&text.Contains("今日截止")&&!text.Contains("不应出现的删除项")&&!text.Contains("不计入本周的完成项"),"完成周期/删除排除/逾期统计错误。");
        Check(text.Contains("\\[材料\\]")&&!text.Contains("\n# 标题"),"任务标题允许注入Markdown段落。");
        var files=Directory.GetFiles(output,"*.md");
        var second=await service.GenerateAsync(settings,now.AddMinutes(1),true,CancellationToken.None);
        Check(second.Exported==4&&second.Warnings.Count==0&&(await File.ReadAllTextAsync(weekly.ReportFilePath!)).Contains("18:01"),"同周期原位更新失败。");
        Check(Directory.GetFiles(output,"*.md").Length==4,"同周期重复生成了额外文件。");
        var restarted=new MarkdownReportService(new LocalTodoStore(Path.Combine(root,"encrypted")),output);
        var unchanged=await restarted.GenerateAsync(settings,now.AddMinutes(2),false,CancellationToken.None);
        Check(unchanged.Generated==0,"重启丢失去重，自动重复写报告。");
        weekly=(await store.ReadAsync()).Single(x=>x.Id==weekly.Id);
        var editedPath=weekly.ReportFilePath!;await File.WriteAllTextAsync(editedPath,"用户手动编辑的工作总结");
        await store.MutateAsync(tasks=>tasks.Single(x=>x.Id=="pending").Title="更新后的业务反馈");
        var edited=await service.GenerateAsync(settings,now.AddMinutes(3),false,CancellationToken.None);
        weekly=(await store.ReadAsync()).Single(x=>x.Id==weekly.Id);
        Check(await File.ReadAllTextAsync(editedPath)=="用户手动编辑的工作总结"&&weekly.ReportFilePath!=editedPath&&edited.Warnings.Count==1,"自动更新覆盖手动修改。");
        var autoPath=weekly.ReportFilePath;await store.MutateAsync(tasks=>tasks.Single(x=>x.Id=="pending").Title="再次更新业务反馈");
        await service.GenerateAsync(settings,now.AddMinutes(4),false,CancellationToken.None);
        Check((await store.ReadAsync()).Single(x=>x.Id==weekly.Id).ReportFilePath==autoPath,"自动副本不能原位更新。");
        var changedDir=Path.Combine(root,"custom");settings.OutputDirectory=changedDir;
        await service.GenerateAsync(settings,now.AddMinutes(5),true,CancellationToken.None);
        Check(Directory.GetFiles(changedDir,"*.md").Length==4&&File.Exists(editedPath),"改变目录删除旧记录或未导出新目录。");
        var blocker=Path.Combine(root,"blocked-directory");await File.WriteAllTextAsync(blocker,"not a directory");settings.OutputDirectory=blocker;
        var failed=await service.GenerateAsync(settings,now.AddMinutes(6),true,CancellationToken.None);
        Check(failed.Generated==4&&failed.Exported==0&&failed.Warnings.Count==4&&(await store.ReadAsync()).Count(x=>x.ReportKey is not null)==4,"磁盘错误丢失本机总结。");
        var noRetry=await restarted.GenerateAsync(settings,now.AddMinutes(7),false,CancellationToken.None);
        Check(noRetry.Generated==0&&noRetry.Warnings.Count==0,"目录失败后后台反复重试刷屏。");
        settings.OutputDirectory=output;var recovered=await restarted.GenerateAsync(settings,now.AddMinutes(8),true,CancellationToken.None);
        Check(recovered.Exported==4&&(await store.ReadAsync()).Where(x=>x.ReportKey is not null).All(x=>x.ReportFileError==""),"手动重试不能恢复。");
        var config=new AppSettings{Reports=settings};var configStore=new SecureSettingsStore(Path.Combine(root,"config"));await configStore.SaveAsync(config);
        Check((await configStore.LoadAsync()).Reports.OutputDirectory==output,"总结目录未持久化。");
        var disabled=new WorkSummarySettings{WeeklyEnabled=false,MonthlyEnabled=false};
        Check((await service.GenerateAsync(disabled,now,true,CancellationToken.None)).Generated==0,"全关仍生成总结。");
        using(var cts=new CancellationTokenSource()){cts.Cancel();try{await service.GenerateAsync(settings,now,true,cts.Token);throw new Exception("取消未生效。");}catch(OperationCanceledException){}}
        var legacy=new LocalTodoTask{Title="旧版周报",Notes="【本周期已完成】\n✓ 已有内容",ReportKey="legacy"};
        var export=Path.Combine(root,"legacy.md");await MarkdownReportService.ExportCopyAsync(export,MarkdownReportService.AsMarkdown(legacy),CancellationToken.None);
        Check((await File.ReadAllTextAsync(export)).Contains("已有内容"),"旧版总结导出丢失内容。");
        var collisionReport=new LocalTodoTask{Title="同名文件"};await File.WriteAllTextAsync(Path.Combine(output,"同名文件.md"),"无关联文件");
        var collision=await MarkdownReportService.WriteManagedAsync(collisionReport,output,"新自动内容",CancellationToken.None);
        Check(collision.PreservedEditedFile&&await File.ReadAllTextAsync(Path.Combine(output,"同名文件.md"))=="无关联文件","覆盖无关联同名文件。");
        Console.WriteLine("1.9 Markdown总结通过：四周期、UTF8/转义、完成与逾期统计、重启去重、手动编辑保护/副本更新、自定义目录、失败本机保留且不循环重试、手动恢复、旧报告导出、无关联同名保护、取消。无模型或Graph依赖。");
    }
}
