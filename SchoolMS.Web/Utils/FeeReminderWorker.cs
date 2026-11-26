using SchoolMS.Services;

namespace SchoolMS.Web.Utils;

/// <summary>
/// Checks every half hour (while the website is running) whether automatic fee reminders are due. It runs only on the
/// live site (never in Development, which uses the same database) and only in the daytime. appsettings "FeeReminder":
/// { "Enabled": true, "DueDay": 5, "FromHour": 10, "ToHour": 20 } - all optional.
/// </summary>
public class FeeReminderWorker(IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment env, ILogger<FeeReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (env.IsDevelopment() || !config.GetValue("FeeReminder:Enabled", true)) return;
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stop);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
            do
            {
                var now = DateTime.Now;
                if (now.Hour >= config.GetValue("FeeReminder:FromHour", 10) && now.Hour < config.GetValue("FeeReminder:ToHour", 20))
                    RunOnce(now);
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { /* the site is shutting down */ }
    }

    void RunOnce(DateTime now)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var sent = scope.ServiceProvider.GetRequiredService<FeeReminderService>().Run(now, config.GetValue("FeeReminder:DueDay", 5));
            if (sent > 0) log.LogInformation("Automatic fee reminder sent to {Count} parents.", sent);
        }
        // a failed check must never take the website down; it is tried again in half an hour
        catch (Exception ex) { log.LogError(ex, "Automatic fee reminder failed."); }
    }
}
