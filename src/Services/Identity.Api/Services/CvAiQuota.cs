using Microsoft.Extensions.Options;

namespace Identity.Api.Services;

public sealed class CvAiOptions
{
    public int ReviewsPerDay { get; set; } = 5;
    public int ChatsPerDay { get; set; } = 15;
    public Guid? MockFaultUserId { get; set; }
}

public sealed class CvAiQuota(TimeProvider clock, IOptions<CvAiOptions> options)
{
    private readonly object gate = new();
    private readonly Dictionary<(Guid UserId, bool Chat), int> used = [];
    private readonly HashSet<(Guid UserId, bool Chat)> running = [];
    private DateOnly day;

    public Reservation Reserve(Guid userId, bool chat)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (today != day)
            {
                used.Clear();
                day = today;
            }

            var key = (userId, chat);
            var limit = chat ? options.Value.ChatsPerDay : options.Value.ReviewsPerDay;
            var count = used.GetValueOrDefault(key);
            if (count >= limit)
            {
                var seconds = (int)Math.Ceiling((now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime).TotalSeconds);
                return new(null, 0, Math.Max(seconds, 1));
            }
            if (!running.Add(key)) return new(null, limit - count, 0);

            used[key] = count + 1;
            return new(new Lease(this, key), limit - count - 1, 0);
        }
    }

    public sealed record Reservation(Lease? Request, int Remaining, int RetryAfter);

    public sealed class Lease(CvAiQuota owner, (Guid UserId, bool Chat) key) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.gate) owner.running.Remove(key);
        }
    }
}
