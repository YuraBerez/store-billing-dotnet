namespace StoreBilling.GooglePlay;

/// <summary>Settings for the Google Play package.</summary>
public sealed class GooglePlayOptions
{
    /// <summary>The package name of the app (required), for example <c>com.example.app</c>.</summary>
    public string PackageName { get; set; } = "";

    /// <summary>
    /// The JSON key of a Google Cloud service account that has access to the app in Play Console.
    /// Required for every Google Play Developer API call and when <see cref="ResolveState"/> is
    /// <see langword="true"/>. Keep it in a secret store; the library never logs it.
    /// </summary>
    public string ServiceAccountJson { get; set; } = "";

    /// <summary>
    /// The environments to accept. A test purchase is <see cref="StoreEnvironment.Sandbox"/>; other
    /// purchases are <see cref="StoreEnvironment.Production"/>.
    /// </summary>
    public StoreEnvironments AcceptedEnvironments { get; set; } = StoreEnvironments.Production | StoreEnvironments.Sandbox;

    /// <summary>
    /// The audience of the Pub/Sub push subscription: the <c>aud</c> claim of the push token. Set
    /// this and <see cref="PushServiceAccountEmail"/> together, or neither. Required to verify a push
    /// request.
    /// </summary>
    public string PushAudience { get; set; } = "";

    /// <summary>
    /// The email of the service account that the Pub/Sub push subscription uses to sign its tokens:
    /// the <c>email</c> claim of the push token. Set this and <see cref="PushAudience"/> together,
    /// or neither.
    /// </summary>
    public string PushServiceAccountEmail { get; set; } = "";

    /// <summary>
    /// When <see langword="true"/> (default), a notification that has a purchase token gets the
    /// current state of the purchase from the Google Play Developer API.
    /// </summary>
    public bool ResolveState { get; set; } = true;

    /// <summary>The base URL of the Google Play Developer API. Must use https.</summary>
    public Uri ApiBaseUrl { get; set; } = new("https://androidpublisher.googleapis.com/");

    /// <summary>The URL of the Google signing keys (JWKS). <see langword="null"/> uses the Google default. Tests set it.</summary>
    internal Uri? PushCertificatesUrl { get; set; }
}
