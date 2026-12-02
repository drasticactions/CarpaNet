using System.Runtime.InteropServices.JavaScript;

namespace CarpaNet.Spaces.Crypto;

// WebCrypto bindings for P-256 and HMAC
internal static partial class BrowserSpaceCryptoInterop
{
    private const string ModuleName = "carpanet-space-crypto";

    private static Task? _initTask;

    internal static Task EnsureInitializedAsync() => _initTask ??= InitializeCoreAsync();

    private static async Task InitializeCoreAsync()
    {
        const string moduleSource = """
            const b64 = (bytes) => {
                let s = "";
                for (let i = 0; i < bytes.length; i++) s += String.fromCharCode(bytes[i]);
                return btoa(s);
            };
            const unb64 = (s) => Uint8Array.from(atob(s), c => c.charCodeAt(0));
            const urlb64 = (s) => s.replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");

            export async function generateKey() {
                const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign"]);
                const jwk = await crypto.subtle.exportKey("jwk", pair.privateKey);
                return JSON.stringify({ x: jwk.x, y: jwk.y, d: jwk.d });
            }

            export async function ecdh(x, y, d, peerX, peerY) {
                const priv = await crypto.subtle.importKey("jwk", { kty: "EC", crv: "P-256", x, y, d }, { name: "ECDH", namedCurve: "P-256" }, false, ["deriveBits"]);
                const pub = await crypto.subtle.importKey("jwk", { kty: "EC", crv: "P-256", x: peerX, y: peerY }, { name: "ECDH", namedCurve: "P-256" }, false, []);
                const bits = await crypto.subtle.deriveBits({ name: "ECDH", public: pub }, priv, 256);
                return b64(new Uint8Array(bits));
            }

            export async function signEs256(x, y, d, data) {
                const key = await crypto.subtle.importKey("jwk", { kty: "EC", crv: "P-256", x, y, d }, { name: "ECDSA", namedCurve: "P-256" }, false, ["sign"]);
                const sig = await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, key, unb64(data));
                return b64(new Uint8Array(sig));
            }

            export async function hmacSha256(key, data) {
                const k = await crypto.subtle.importKey("raw", unb64(key), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
                const mac = await crypto.subtle.sign("HMAC", k, unb64(data));
                return b64(new Uint8Array(mac));
            }
            """;

        var dataUri = "data:text/javascript;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(moduleSource));
        await JSHost.ImportAsync(ModuleName, dataUri).ConfigureAwait(false);
    }

    [JSImport("generateKey", ModuleName)]
    internal static partial Task<string> GenerateKeyAsync();

    [JSImport("ecdh", ModuleName)]
    internal static partial Task<string> EcdhAsync(string x, string y, string d, string peerX, string peerY);

    [JSImport("signEs256", ModuleName)]
    internal static partial Task<string> SignEs256Async(string x, string y, string d, string data);

    [JSImport("hmacSha256", ModuleName)]
    internal static partial Task<string> HmacSha256Async(string key, string data);
}
