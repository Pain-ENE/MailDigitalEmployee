namespace MailDigitalEmployee.App.Services;

// Owned by the UI dispatcher. Multiple explicit budget changes coalesce into one pass.
// A failed pass is consumed, never automatically re-enqueued.
public sealed class BudgetRefreshQueue
{
    public bool HasPending { get; private set; }
    public bool IsRunning { get; private set; }
    public void Request() => HasPending = true;
    public void CancelPending() => HasPending = false;
    public async Task RunIfIdleAsync(Func<bool> isBusy, Func<Task> refresh)
    {
        if (IsRunning || !HasPending || isBusy()) return;
        IsRunning = true;
        try
        {
            while (HasPending && !isBusy())
            {
                HasPending = false;
                await refresh();
            }
        }
        finally { IsRunning = false; }
    }
}
