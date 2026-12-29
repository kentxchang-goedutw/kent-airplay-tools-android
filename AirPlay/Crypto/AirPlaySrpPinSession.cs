using System;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;

namespace TouShangLaiAirPlay.AirPlay.Crypto
{
    /// <summary>
    /// AirPlay Legacy Pair-Pin (POST /pair-setup-pin) SRP-6a (RFC 5054 2048-bit, g=2, SHA-1)
    /// + AES-128-GCM Ed25519 public key exchange.
    /// </summary>
    public sealed class AirPlaySrpPinSession
    {
        // RFC 5054 Appendix A - 2048-bit safe prime N
        private const string PrimeNHex =
            "AC6BDB41324A9A9BF166DE5E1389582FAF72B6651987EE07FC3192943DB56050" +
            "A37329CBB4A099ED8193E0757767A13DD52312AB4B03310DCD7F48A9DA04FD50" +
            "E8083969EDB767B0CF6095179A163AB3661A05FBD5FAAAE82918A9962F0B93B8" +
            "55F97993EC975EEAA80D740ADBF4FF747359D041D5C33EA71D281E446B14773B" +
            "CA97B43A23FB801676BD207A436C6481F1D2B9078717461A5B9D32E688F87748" +
            "544523B524B0D57D5EA77A2775D2ECFA032CFBDBF52FB3786160279004E57AE6" +
            "AF874E7303CE53299CCC041C7BC308D82A5698F3A8D0C38271AE35F8E9DBFBB6" +
            "94B5C803D89F7AE435DE236D525F54759B65E372FCD68EF20FA7111F9E4AFF73";

        private static readonly BigInteger N = new(1, Convert.FromHexString(PrimeNHex));
        private static readonly BigInteger G = BigInteger.Two;
        private static readonly byte[] NBytes = ToFixedUnsignedBytes(N, 256);
        private static readonly byte[] GBytesPadded = ToFixedUnsignedBytes(G, 256);
        private static readonly byte[] GBytesMinimal = { 0x02 };
        private static readonly BigInteger KMultiplier = ComputeKMultiplier();

        private string _user = string.Empty;
        private byte[] _salt = Array.Empty<byte>();
        private BigInteger _v = BigInteger.Zero;
        private BigInteger _b = BigInteger.Zero;
        private BigInteger _B = BigInteger.Zero;
        private byte[] _BBytes = Array.Empty<byte>();
        private byte[] _sessionKeyK = Array.Empty<byte>();

        public bool PinVerified { get; private set; }
        public byte[]? ClientEdPublicKey { get; private set; }
        public string MatchedVariant { get; private set; } = string.Empty;

        private static BigInteger ComputeKMultiplier()
        {
            using var sha1 = SHA1.Create();
            byte[] buf = new byte[512];
            Buffer.BlockCopy(NBytes, 0, buf, 0, 256);
            Buffer.BlockCopy(GBytesPadded, 0, buf, 256, 256);
            return new BigInteger(1, sha1.ComputeHash(buf));
        }

        /// <summary>
        /// Stage 1: Receives client user & PIN, generates 16-byte salt and 256-byte server public key B.
        /// </summary>
        public (byte[] Salt, byte[] ServerPublicKeyB) Start(string user, string pin)
        {
            _user = user ?? string.Empty;
            _salt = RandomNumberGenerator.GetBytes(16);
            if (_salt[0] == 0) _salt[0] = 0x80; // avoid leading-zero mismatch with BN_bn2bin

            // x = SHA1(salt || SHA1(user || ":" || pin))
            byte[] innerHash = SHA1.HashData(Encoding.UTF8.GetBytes($"{_user}:{pin}"));
            byte[] xInput = new byte[_salt.Length + innerHash.Length];
            Buffer.BlockCopy(_salt, 0, xInput, 0, _salt.Length);
            Buffer.BlockCopy(innerHash, 0, xInput, _salt.Length, innerHash.Length);
            BigInteger x = new(1, SHA1.HashData(xInput));

            _v = G.ModPow(x, N);

            byte[] bRand = RandomNumberGenerator.GetBytes(32);
            _b = new BigInteger(1, bRand);
            // B = (k * v + g^b) mod N
            _B = KMultiplier.Multiply(_v).Add(G.ModPow(_b, N)).Mod(N);
            _BBytes = ToFixedUnsignedBytes(_B, 256);

            PinVerified = false;
            return (_salt, _BBytes);
        }

        /// <summary>
        /// Stage 2: Verifies client's A (pk) and M1 (proof). Returns M2 (proof) if PIN matches, else null.
        /// </summary>
        public byte[]? VerifyClientProof(byte[] clientPublicKeyA, byte[] clientProofM1)
        {
            if (clientPublicKeyA == null || clientPublicKeyA.Length == 0 ||
                clientProofM1 == null || clientProofM1.Length != 20)
                return null;

            BigInteger A = new(1, clientPublicKeyA);
            if (A.Mod(N).SignValue == 0)
                return null;

            byte[] aPadded = ToFixedUnsignedBytes(A, 256);

            // u = SHA1(PAD(A) || PAD(B))
            byte[] uInput = new byte[512];
            Buffer.BlockCopy(aPadded, 0, uInput, 0, 256);
            Buffer.BlockCopy(_BBytes, 0, uInput, 256, 256);
            BigInteger u = new(1, SHA1.HashData(uInput));
            if (u.SignValue == 0)
                return null;

            // S = (A * v^u)^b mod N
            BigInteger S = A.Multiply(_v.ModPow(u, N)).Mod(N).ModPow(_b, N);
            byte[] sStripped = S.ToByteArrayUnsigned();
            byte[] sPadded = ToFixedUnsignedBytes(S, 256);

            byte[] aStripped = A.ToByteArrayUnsigned();
            byte[] bStripped = _B.ToByteArrayUnsigned();

            // Apple AirPlay pair-setup-pin uses MGF1-SHA1: K = SHA1(S || 00000000) || SHA1(S || 00000001) (40B)
            (string Name, byte[] Key)[] kCandidates =
            {
                ("AppleMGF1(S)", AppleMgf1Sha1(sStripped)),
                ("AppleMGF1(PAD(S))", AppleMgf1Sha1(sPadded)),
                ("SHA1(S)", SHA1.HashData(sStripped)),
                ("SHA1_Interleave(S)", Sha1Interleave(sStripped))
            };

            (string Name, byte[] GHash)[] gHashCandidates =
            {
                ("H(g_1B)", SHA1.HashData(GBytesMinimal)),
                ("H(g_256B)", SHA1.HashData(GBytesPadded))
            };

            (string Name, byte[] ABytes, byte[] BBytes)[] abCandidates =
            {
                ("AB_stripped", aStripped, bStripped),
                ("AB_padded", aPadded, _BBytes),
                ("AB_raw", clientPublicKeyA, _BBytes)
            };

            foreach (var kc in kCandidates)
            {
                foreach (var gc in gHashCandidates)
                {
                    foreach (var abc in abCandidates)
                    {
                        byte[] expectedM1 = ComputeM1(abc.ABytes, abc.BBytes, gc.GHash, kc.Key);
                        if (FixedTimeEquals(clientProofM1, expectedM1))
                        {
                            _sessionKeyK = kc.Key;
                            PinVerified = true;
                            MatchedVariant = $"{kc.Name}+{gc.Name}+{abc.Name}";

                            // M2 = SHA1(A || M1 || K)
                            byte[] m2Input = new byte[abc.ABytes.Length + clientProofM1.Length + _sessionKeyK.Length];
                            Buffer.BlockCopy(abc.ABytes, 0, m2Input, 0, abc.ABytes.Length);
                            Buffer.BlockCopy(clientProofM1, 0, m2Input, abc.ABytes.Length, clientProofM1.Length);
                            Buffer.BlockCopy(_sessionKeyK, 0, m2Input, abc.ABytes.Length + clientProofM1.Length, _sessionKeyK.Length);
                            return SHA1.HashData(m2Input);
                        }
                    }
                }
            }

            PinVerified = false;
            return null;
        }

        /// <summary>
        /// Stage 3: Decrypts client's Ed25519 public key using AES-128-GCM (iv+1),
        /// and encrypts server's Ed25519 public key using AES-128-GCM (iv+2).
        /// </summary>
        public (byte[] ServerEpk, byte[] ServerAuthTag)? ExchangeKeys(byte[] clientEpk, byte[] clientAuthTag, byte[] serverEdPublicKey)
        {
            if (!PinVerified || _sessionKeyK.Length == 0 ||
                clientEpk == null || clientAuthTag == null || clientAuthTag.Length != 16)
                return null;

            byte[] aesKey = DerivePairSetupBytes("Pair-Setup-AES-Key", _sessionKeyK, 16);
            byte[] aesIv = DerivePairSetupBytes("Pair-Setup-AES-IV", _sessionKeyK, 16);

            // Decrypt client epk with iv + 1
            IncrementBe(aesIv);
            byte[]? clientPub = AesGcmDecrypt(aesKey, aesIv, clientEpk, clientAuthTag);
            if (clientPub == null || clientPub.Length < 32)
                return null;

            ClientEdPublicKey = clientPub;

            // Encrypt server Ed25519 public key with iv + 2
            IncrementBe(aesIv);
            return AesGcmEncrypt(aesKey, aesIv, serverEdPublicKey);
        }

        private byte[] ComputeM1(byte[] aBytes, byte[] bBytes, byte[] hg, byte[] keyK)
        {
            byte[] hn = SHA1.HashData(NBytes);
            byte[] xorNg = new byte[20];
            for (int i = 0; i < 20; i++) xorNg[i] = (byte)(hn[i] ^ hg[i]);

            byte[] hu = SHA1.HashData(Encoding.UTF8.GetBytes(_user));

            int total = 20 + 20 + _salt.Length + aBytes.Length + bBytes.Length + keyK.Length;
            byte[] buf = new byte[total];
            int pos = 0;
            Buffer.BlockCopy(xorNg, 0, buf, pos, 20); pos += 20;
            Buffer.BlockCopy(hu, 0, buf, pos, 20); pos += 20;
            Buffer.BlockCopy(_salt, 0, buf, pos, _salt.Length); pos += _salt.Length;
            Buffer.BlockCopy(aBytes, 0, buf, pos, aBytes.Length); pos += aBytes.Length;
            Buffer.BlockCopy(bBytes, 0, buf, pos, bBytes.Length); pos += bBytes.Length;
            Buffer.BlockCopy(keyK, 0, buf, pos, keyK.Length);
            return SHA1.HashData(buf);
        }

        private static byte[] AppleMgf1Sha1(byte[] s)
        {
            byte[] buf = new byte[s.Length + 4];
            Buffer.BlockCopy(s, 0, buf, 0, s.Length);
            // Counter = 0 (00 00 00 00)
            byte[] part1 = SHA1.HashData(buf);
            // Counter = 1 (00 00 00 01)
            buf[s.Length + 3] = 1;
            byte[] part2 = SHA1.HashData(buf);

            byte[] result = new byte[40];
            Buffer.BlockCopy(part1, 0, result, 0, 20);
            Buffer.BlockCopy(part2, 0, result, 20, 20);
            return result;
        }

        private static byte[] Sha1Interleave(byte[] s)
        {
            int offset = 0;
            while (offset < s.Length && s[offset] == 0) offset++;
            int len = s.Length - offset;
            if ((len & 1) == 1)
            {
                offset++;
                len--;
            }

            int half = len / 2;
            byte[] even = new byte[half];
            byte[] odd = new byte[half];
            for (int i = 0; i < half; i++)
            {
                even[i] = s[offset + i * 2];
                odd[i] = s[offset + i * 2 + 1];
            }

            byte[] g = SHA1.HashData(even);
            byte[] h = SHA1.HashData(odd);

            byte[] result = new byte[40];
            for (int i = 0; i < 20; i++)
            {
                result[i * 2] = g[i];
                result[i * 2 + 1] = h[i];
            }
            return result;
        }

        private static byte[] DerivePairSetupBytes(string label, byte[] keyK, int outLen)
        {
            byte[] labelBytes = Encoding.UTF8.GetBytes(label);
            byte[] input = new byte[labelBytes.Length + keyK.Length];
            Buffer.BlockCopy(labelBytes, 0, input, 0, labelBytes.Length);
            Buffer.BlockCopy(keyK, 0, input, labelBytes.Length, keyK.Length);
            byte[] digest = SHA512.HashData(input);
            byte[] output = new byte[outLen];
            Buffer.BlockCopy(digest, 0, output, 0, outLen);
            return output;
        }

        private static void IncrementBe(byte[] iv)
        {
            for (int i = iv.Length - 1; i >= 0; i--)
            {
                iv[i]++;
                if (iv[i] != 0) break;
            }
        }

        private static byte[]? AesGcmDecrypt(byte[] key, byte[] iv, byte[] ciphertext, byte[] tag)
        {
            try
            {
                var gcm = new GcmBlockCipher(new AesEngine());
                gcm.Init(false, new AeadParameters(new KeyParameter(key), 128, iv));
                byte[] combined = new byte[ciphertext.Length + tag.Length];
                Buffer.BlockCopy(ciphertext, 0, combined, 0, ciphertext.Length);
                Buffer.BlockCopy(tag, 0, combined, ciphertext.Length, tag.Length);

                byte[] output = new byte[gcm.GetOutputSize(combined.Length)];
                int len = gcm.ProcessBytes(combined, 0, combined.Length, output, 0);
                len += gcm.DoFinal(output, len);

                if (len == output.Length) return output;
                byte[] trimmed = new byte[len];
                Buffer.BlockCopy(output, 0, trimmed, 0, len);
                return trimmed;
            }
            catch
            {
                return null;
            }
        }

        private static (byte[] Ciphertext, byte[] Tag) AesGcmEncrypt(byte[] key, byte[] iv, byte[] plaintext)
        {
            var gcm = new GcmBlockCipher(new AesEngine());
            gcm.Init(true, new AeadParameters(new KeyParameter(key), 128, iv));

            byte[] output = new byte[gcm.GetOutputSize(plaintext.Length)];
            int len = gcm.ProcessBytes(plaintext, 0, plaintext.Length, output, 0);
            len += gcm.DoFinal(output, len);

            int ctLen = len - 16;
            byte[] ct = new byte[ctLen];
            byte[] tag = new byte[16];
            Buffer.BlockCopy(output, 0, ct, 0, ctLen);
            Buffer.BlockCopy(output, ctLen, tag, 0, 16);
            return (ct, tag);
        }

        private static byte[] ToFixedUnsignedBytes(BigInteger value, int length)
        {
            byte[] raw = value.ToByteArrayUnsigned();
            if (raw.Length == length) return raw;
            byte[] result = new byte[length];
            if (raw.Length > length)
                Buffer.BlockCopy(raw, raw.Length - length, result, 0, length);
            else
                Buffer.BlockCopy(raw, 0, result, length - raw.Length, raw.Length);
            return result;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            return CryptographicOperations.FixedTimeEquals(a, b);
        }
    }
}
