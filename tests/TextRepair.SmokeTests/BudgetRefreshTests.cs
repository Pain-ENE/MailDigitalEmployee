using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

static class BudgetRefreshTests
{
    private static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    public static async Task RunAsync()
    {
        var queue=new BudgetRefreshQueue();var busy=true;var passes=0;
        queue.Request();queue.Request();
        await queue.RunIfIdleAsync(()=>busy,()=>{passes++;return Task.CompletedTask;});
        Check(queue.HasPending&&passes==0,"忙碌时不应丢弃恢复检查或并发执行。");
        busy=false;
        await queue.RunIfIdleAsync(()=>busy,()=>{passes++;return Task.CompletedTask;});
        Check(passes==1&&!queue.HasPending&&!queue.IsRunning,"重复调高额度没有合并成单次检查。");
        await queue.RunIfIdleAsync(()=>busy,()=>{passes++;return Task.CompletedTask;});
        Check(passes==1,"未修改额度仍重复执行。");
        queue.Request();
        await queue.RunIfIdleAsync(()=>false,async()=>
        {
            passes++;if(passes==2){queue.Request();queue.Request();}
            await queue.RunIfIdleAsync(()=>false,()=>throw new Exception("恢复检查发生重入。"));
        });
        Check(passes==3&&!queue.HasPending,"执行期间的多次修改未合并成一次后续检查。");
        queue.Request();
        try{await queue.RunIfIdleAsync(()=>false,()=>throw new InvalidOperationException("模拟网络失败"));}
        catch(InvalidOperationException ex) when(ex.Message=="模拟网络失败"){}
        Check(!queue.HasPending&&!queue.IsRunning,"失败检查不应自动重新排队。");
        queue.Request();queue.CancelPending();
        await queue.RunIfIdleAsync(()=>false,()=>throw new Exception("调低额度后仍执行旧恢复请求。"));

        var folder=Path.Combine(Path.GetTempPath(),"MailDigitalEmployee-budget-refresh-"+Guid.NewGuid().ToString("N"));
        var usage=new TokenUsageStore(folder);
        var handler=new FakeModelHandler{Content="{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"{\\\"isActionable\\\":false,\\\"summary\\\":\\\"测试\\\",\\\"confidence\\\":90}\"}}],\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":10,\"total_tokens\":30}}"};
        using var http=new System.Net.Http.HttpClient(handler);
        var budget=new TokenBudgetSettings{Enabled=true,DailyLimit=100};
        var api=new OpenAiCompatibleIntentService(budget,http,usage);
        var model=new ModelConnectionSettings{BaseUrl="https://quota.example.test/v1",Model="mock"};
        var mail=new MailMessageSnapshot{MessageId="budget-blocked",Sender="test@example.test",Body="测试",Subject="测试"};
        try{await api.AnalyzeAsync(model,mail,[],CancellationToken.None);throw new Exception("不足额度未拒绝。");}
        catch(TokenBudgetExceededException){}
        Check(handler.Calls==0&&(await usage.ReadAsync()).Count==0,"额度拒绝产生了模型请求或虚假消耗。");
        budget.DailyLimit=100_000;queue.Request();queue.Request();
        await queue.RunIfIdleAsync(()=>false,async()=>{await api.AnalyzeAsync(model,mail,[],CancellationToken.None);});
        Check(handler.Calls==1&&(await usage.ReadAsync()).Sum(x=>x.TotalTokens)==30,"提高额度后未按新上限恢复或触发重复请求。");
        budget.DailyLimit=1;queue.Request();
        try{await queue.RunIfIdleAsync(()=>false,async()=>{await api.AnalyzeAsync(model,mail,[],CancellationToken.None);});throw new Exception("不足的新额度未继续保护。");}
        catch(TokenBudgetExceededException){}
        Check(handler.Calls==1&&!queue.HasPending,"不足的新额度仍发送请求或自动重试。");
        var freshFolder=Path.Combine(folder,"fresh-install");var freshUsage=new TokenUsageStore(freshFolder);
        var freshSettings=await new SecureSettingsStore(freshFolder).LoadAsync();
        Check(freshSettings.TokenBudget.Enabled&&freshSettings.TokenBudget.DailyLimit==100_000_000&&freshSettings.Model.MaxOutputTokens==4096,"新安装默认额度与单次输出混淆。");
        var reservations=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>freshUsage.ReserveAsync("并发测试","mock",20_000,ModelConnectionSettings.MaximumOutputTokens,freshSettings.TokenBudget,CancellationToken.None)));
        Check(reservations.Length==3&&(await freshUsage.ReadAsync()).Sum(x=>x.TotalTokens)==1_239_648,"1亿默认额度无法支持3个384K上限预留。");
        foreach(var reservation in reservations)await freshUsage.CompleteAsync(reservation.Id,100,50,150,"模拟完成");
        Check((await freshUsage.ReadAsync()).Sum(x=>x.TotalTokens)==450,"预留完成后未按实际消耗结算。");
        var preservedStore=new SecureSettingsStore(Path.Combine(folder,"existing-install"));
        foreach(var existing in new[]{new TokenBudgetSettings{Enabled=true,DailyLimit=1_000_000},new TokenBudgetSettings{Enabled=false,DailyLimit=12_345}})
        {
            var configuration=AppSettings.CreateDefault();configuration.TokenBudget=existing;await preservedStore.SaveAsync(configuration);
            var reloaded=await new SecureSettingsStore(Path.Combine(folder,"existing-install")).LoadAsync();
            Check(reloaded.TokenBudget.DailyLimit==existing.DailyLimit&&reloaded.TokenBudget.Enabled==existing.Enabled,"升级覆盖了用户已保存的预算选择。");
        }
        Console.WriteLine("1.7.3 默认额度通过：新安装1亿、单次默认4096、3并发384K预留和实际结算、原有额度及开关保留。");
        Console.WriteLine("1.7.2 额度恢复通过：忙碌延后、合并修改、不重入、失败不重排、取消旧请求、提高后单次恢复、仍不足时零HTTP。");
    }
}
