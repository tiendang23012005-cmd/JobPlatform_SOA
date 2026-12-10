namespace Client.Blazor.Services;

public sealed class NotificationChanges
{
    public event Action? Updated;

    public void Notify() => Updated?.Invoke();
}
