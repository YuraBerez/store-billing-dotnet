using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore.Tests.Verification;

public sealed class JwsReaderTests
{
    [Theory]
    [InlineData("A")]
    [InlineData("AAAAA")]
    [InlineData("a+b")]
    [InlineData("a=b=")]
    public void Malformed_base64url_is_MalformedData(string value)
    {
        var e = Assert.Throws<SignatureVerificationException>(() => JwsReader.DecodeBase64Url(value));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Theory]
    [InlineData("AAAAA.AAAA.AAAA")]
    [InlineData("AAAA.a+b.AAAA")]
    [InlineData("AAAA.AAAA.a=b=")]
    public void Read_with_a_malformed_part_is_MalformedData(string jws)
    {
        var e = Assert.Throws<SignatureVerificationException>(() => JwsReader.Read(jws));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }
}
