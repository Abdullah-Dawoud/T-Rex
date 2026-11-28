namespace MemoryDemo;

public sealed class PaymentService
{
    private readonly HashSet<string> _accepted = [];
    // Demo only: this in-memory set illustrates an idempotency boundary, not durable payment processing.
    public bool CreateCertificate(string idempotencyKey) => _accepted.Add(idempotencyKey);
}

public sealed class TreasuryService
{
    public decimal ApplyCorrection(decimal balance, decimal delta) => balance + delta;
}
