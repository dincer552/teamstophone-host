using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using TeamToPhone;

class RelayCryptoTests
{
    static int Main()
    {
        try
        {
            string secret = RelayCrypto.NewSecret();
            string pairId = "pair-test-001";
            string deviceId = "device-test-001";
            string source = "{\"type\":\"request\",\"requestId\":\"test-1\",\"operation\":\"state.get\"}";

            string envelopeJson = RelayCrypto.EncryptJson(source, pairId, deviceId, secret);
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            Dictionary<string, object> envelope =
                serializer.Deserialize<Dictionary<string, object>>(envelopeJson);
            string recovered = RelayCrypto.DecryptJson(envelope, pairId, deviceId, secret);
            if (recovered != source) throw new Exception("Encrypt/decrypt round-trip failed.");

            string signed = "TTP1|device-connect|host-test|pair-test-001|device-test-001|nonce-test";
            string proof = RelayCrypto.CreateProof(secret, signed);
            if (!RelayCrypto.VerifyProof(secret, signed, proof))
                throw new Exception("Valid device proof was rejected.");
            if (RelayCrypto.VerifyProof(secret, signed + "-tampered", proof))
                throw new Exception("Tampered device proof was accepted.");

            string originalMac = Convert.ToString(envelope["mac"]);
            envelope["mac"] = RelayCrypto.Base64UrlEncode(new byte[32]);
            bool rejected = false;
            try { RelayCrypto.DecryptJson(envelope, pairId, deviceId, secret); }
            catch { rejected = true; }
            if (!rejected) throw new Exception("Tampered encrypted envelope was accepted.");

            envelope["mac"] = originalMac;
            bool wrongDeviceRejected = false;
            try { RelayCrypto.DecryptJson(envelope, pairId, "other-device", secret); }
            catch { wrongDeviceRejected = true; }
            if (!wrongDeviceRejected) throw new Exception("Wrong device identity was accepted.");

            Console.WriteLine("PASS: E2E encrypt/decrypt, HMAC proof, tamper rejection, device binding.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }
}