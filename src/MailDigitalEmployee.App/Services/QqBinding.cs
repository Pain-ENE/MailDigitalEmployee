using System.Security.Cryptography;
using System.Text;

namespace MailDigitalEmployee.App.Services;

public sealed class QqBinding
{
    private readonly object _gate = new();
    private string? _code;
    private DateTimeOffset _expires;
    private int _attempts;
    public string Create(DateTimeOffset now)
    {
        lock (_gate)
        {
            _code = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString();
            _expires = now.AddMinutes(5); _attempts = 0;
            return _code;
        }
    }
    public void Cancel() { lock (_gate) _code = null; }
    public bool TryConsume(string text, DateTimeOffset now)
    {
        lock (_gate)
        {
            text = text.Trim();
            if (_code is null || now > _expires || !text.StartsWith("绑定", StringComparison.Ordinal)) return false;
            if (++_attempts > 5) { _code = null; return false; }
            var value = text[2..].Trim();
            if (value.StartsWith(':') || value.StartsWith('：')) value = value[1..].Trim();
            var provided = Encoding.UTF8.GetBytes(value);
            if (!CryptographicOperations.FixedTimeEquals(provided, Encoding.UTF8.GetBytes(_code))) return false;
            _code = null; return true;
        }
    }
}
