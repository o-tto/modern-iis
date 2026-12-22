using System.Security.Cryptography;
using System.Text;
using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using ModernIIS.Becca;

namespace ModernIIS.Abby;

public sealed class CertificateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Requests certificates with the HTTP check: Let's Encrypt visits the domain on port 80 and expects our answer.</summary>
public sealed class LetsEncrypt(CertificateFiles files)
{
    /// <param name="showAnswers">Makes the token and answer pairs visible to visitors. Completes when they are.</param>
    public async Task<IssuedCertificate> RequestAsync(LetsEncryptConfig settings, IReadOnlyList<string> hosts, Func<IReadOnlyDictionary<string, string>, Task> showAnswers, CancellationToken token)
    {
        try
        {
            var acme = await SignInAsync(settings);
            var order = await AskAsync(() => acme.NewOrder([.. hosts]));
            var answers = new Dictionary<string, string>();
            var checks = new List<(IAuthorizationContext Authorization, IChallengeContext Challenge)>();
            foreach (var authorization in await AskAsync(order.Authorizations))
            {
                if ((await AskAsync(authorization.Resource)).Status == AuthorizationStatus.Valid) continue; // checked recently
                var challenge = await AskAsync(() => authorization.Http()) ?? throw new CertificateException("Let's Encrypt did not offer the HTTP check.");
                answers[challenge.Token] = challenge.KeyAuthz;
                checks.Add((authorization, challenge));
            }
            await showAnswers(answers);
            foreach (var (_, challenge) in checks) await AskAsync(challenge.Validate);
            foreach (var (authorization, _) in checks) await WaitForCheckAsync(authorization, token);

            await WaitForOrderAsync(order, OrderStatus.Ready, token);
            var key = KeyFactory.NewKey(KeyAlgorithm.ES256);
            await AskAsync(() => order.Finalize(new CsrInfo { CommonName = hosts[0].Length <= 64 ? hosts[0] : null }, key));
            await WaitForOrderAsync(order, OrderStatus.Valid, token);
            var chain = await AskAsync(() => order.Download());
            return new(string.Join('\n', new[] { chain.Certificate }.Concat(chain.Issuers).Select(c => c.ToPem().Trim())), key.ToPem());
        }
        catch (AcmeRequestException e) { throw new CertificateException("Let's Encrypt refused the request: " + (e.Error?.Detail ?? e.Message), e); }
        catch (Exception e) when (e is HttpRequestException or AcmeException || (e is TaskCanceledException && !token.IsCancellationRequested))
        {
            throw new CertificateException("Let's Encrypt cannot be reached: " + e.GetBaseException().Message, e);
        }
    }

    /// <summary>
    /// Every request carries a one-time number that Let's Encrypt may refuse at any moment; the same request is then
    /// simply made again. Certes does that only once, and its download fails on such an answer with a null reference.
    /// </summary>
    private static async Task<T> AskAsync<T>(Func<Task<T>> request)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await request(); }
            catch (AcmeRequestException e) when (attempt < 10 && e.Error?.Type?.EndsWith(":badNonce") == true) { }
            catch (NullReferenceException) when (attempt < 10) { }
            catch (NullReferenceException e) { throw new CertificateException("Let's Encrypt gave an answer that could not be understood.", e); }
        }
    }

    private async Task<AcmeContext> SignInAsync(LetsEncryptConfig settings)
    {
        var directory = new Uri(settings.Directory);
        var id = "account-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.Directory)))[..16].ToLowerInvariant();
        if (files.ReadText(id) is { } pem)
        {
            var known = new AcmeContext(directory, KeyFactory.FromPem(pem));
            try { await AskAsync(known.Account); return known; }
            catch (AcmeRequestException) { } // the account is gone, so make a new one
        }
        var acme = new AcmeContext(directory);
        await AskAsync(() => acme.NewAccount(settings.Email == "" ? [] : ["mailto:" + settings.Email], termsOfServiceAgreed: true));
        files.SaveText(id, acme.AccountKey.ToPem());
        return acme;
    }

    private static async Task WaitForCheckAsync(IAuthorizationContext context, CancellationToken token)
    {
        for (var i = 0; i < 60; i++)
        {
            var authorization = await AskAsync(context.Resource);
            if (authorization.Status == AuthorizationStatus.Valid) return;
            if (authorization.Status is not AuthorizationStatus.Pending)
            {
                var detail = authorization.Challenges?.Select(c => c.Error?.Detail).FirstOrDefault(d => d is not null);
                throw new CertificateException($"Let's Encrypt could not check {authorization.Identifier.Value}. The domain must point to this machine and port 80 must be reachable from the internet. {detail}".Trim());
            }
            await Task.Delay(1000, token);
        }
        throw new CertificateException("Let's Encrypt took too long to check the domain.");
    }

    private static async Task WaitForOrderAsync(IOrderContext context, OrderStatus wanted, CancellationToken token)
    {
        for (var i = 0; i < 60; i++)
        {
            var order = await AskAsync(context.Resource);
            if (order.Status == wanted || order.Status == OrderStatus.Valid) return;
            if (order.Status == OrderStatus.Invalid) throw new CertificateException("Let's Encrypt refused the order. " + order.Error);
            await Task.Delay(1000, token);
        }
        throw new CertificateException("Let's Encrypt took too long to finish the order.");
    }
}
