using StoreBilling.AppStore.Tests.TestPki;

namespace StoreBilling.AppStore.Tests.Models;

public class ModelRedactionTests
{
    private const string Signed = "synthetic.signed.value";
    private const string AccountToken = TestPayloads.AccountToken;

    [Fact]
    public void NotificationData_hides_signed_values()
    {
        var data = new NotificationData
        {
            BundleId = "com.example.app",
            Environment = "Sandbox",
            SignedTransactionInfo = Signed,
            SignedRenewalInfo = Signed,
            Status = 1,
        };

        var text = data.ToString();

        Assert.DoesNotContain(Signed, text);
        Assert.Contains("com.example.app", text);
        Assert.Contains("SignedTransactionInfo = ***", text);
    }

    [Fact]
    public void NotificationPayload_hides_nested_signed_values()
    {
        var payload = new NotificationPayload
        {
            NotificationType = "DID_RENEW",
            NotificationUuid = TestPayloads.NotificationUuid,
            SignedDate = 1,
            Data = new NotificationData { SignedTransactionInfo = Signed },
        };

        var text = payload.ToString();

        Assert.DoesNotContain(Signed, text);
        Assert.Contains("DID_RENEW", text);
    }

    [Fact]
    public void JwsTransaction_hides_the_account_token()
    {
        var transaction = new JwsTransaction { TransactionId = "1000000000000002", AppAccountToken = AccountToken };

        var text = transaction.ToString();

        Assert.DoesNotContain(AccountToken, text);
        Assert.Contains("1000000000000002", text);
        Assert.Contains("AppAccountToken = ***", text);
    }

    [Fact]
    public void JwsRenewalInfo_hides_the_account_token()
    {
        var renewal = new JwsRenewalInfo { OriginalTransactionId = "1000000000000001", AppAccountToken = AccountToken };

        var text = renewal.ToString();

        Assert.DoesNotContain(AccountToken, text);
        Assert.Contains("1000000000000001", text);
    }
}
