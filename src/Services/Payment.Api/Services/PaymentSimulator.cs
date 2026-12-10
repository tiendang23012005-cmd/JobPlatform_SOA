using System.Net;
using System.Text;

namespace Payment.Api.Services;

public sealed class PaymentSimulator(IWebHostEnvironment environment, IConfiguration configuration)
{
    public const string LocalQaEnvironment = "LocalWalletQa";

    private readonly bool _localQa = environment.IsEnvironment(LocalQaEnvironment);
    private readonly HashSet<Guid> _allowedUserIds = environment.IsEnvironment(LocalQaEnvironment)
        ? new(configuration.GetSection("PaymentSimulator:AllowedUserIds").Get<Guid[]>() ?? [])
        : [];
    private readonly string? _callbackBaseUrl = configuration["PaymentSimulator:CallbackBaseUrl"];

    public bool Enabled { get; } = (environment.IsDevelopment() || environment.IsEnvironment("Test") ||
        environment.IsEnvironment("Testing") || environment.IsEnvironment(LocalQaEnvironment)) &&
        configuration.GetValue<bool>("PaymentSimulator:Enabled");

    public string SigningKey { get; } = configuration["PaymentSimulator:SigningKey"] ?? "";

    public bool Allows(Guid userId) => Enabled && (!_localQa || _allowedUserIds.Contains(userId));

    public bool AcceptsCallbackFrom(IPAddress? address) => Enabled && (!_localQa || address is not null &&
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address));

    public void Validate()
    {
        if (!Enabled) return;
        if (string.IsNullOrWhiteSpace(SigningKey) || Encoding.UTF8.GetByteCount(SigningKey) < 32)
            throw new InvalidOperationException("PaymentSimulator:SigningKey phải dài ít nhất 32 byte.");
        if (!_localQa) return;
        if (_allowedUserIds.Count == 0 || _allowedUserIds.Contains(Guid.Empty))
            throw new InvalidOperationException("PaymentSimulator:AllowedUserIds phải có UserId QA hợp lệ.");
        if (!Uri.TryCreate(_callbackBaseUrl, UriKind.Absolute, out var callback) ||
            callback.Scheme != Uri.UriSchemeHttp || !callback.IsLoopback || callback.UserInfo.Length != 0)
            throw new InvalidOperationException("Callback của Payment Simulator local phải dùng địa chỉ HTTP loopback.");
    }
}
