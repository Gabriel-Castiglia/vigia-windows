// Vigia -- the signature of a release.
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 25, 2026
// SPDX-License-Identifier: GPL-2.0-only

#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;

/// <summary>An update installs itself, so a release must carry a valid signature first: ECDSA P-256 / SHA-256, as base64
/// of r||s (64 bytes), by either of the two release keys, over the line "vigia-windows &lt;version&gt; &lt;SHA-256 of
/// the installer&gt;". The line is made here, from the version offered and the installer itself, so a signature is only
/// good for this program, that version and those bytes. Anyone may still download, install and share the program; what
/// the signature stops is an automatic update to a release published by someone else.</summary>
internal static class ReleaseSignature
{
    /// <summary>The signature asset of a release is named as its installer, with this after it.</summary>
    public const string Extension = ".sigv2";

    /// <summary>This program's name in the signed line.</summary>
    public const string ProductId = "vigia-windows";

    /// <summary>The public keys accepted for a release, either one: X||Y of a P-256 point (64 bytes) in base64.</summary>
    public static readonly string[] Keys =
    {
        "A6RpVoY34Wts4tIWkpmbD8BsdZrjb8GXnlS79HO90GfcAPr+dCWy96twq4qxdU8uWPDcJmgyp1UJIc2hLUbEiw==",
        "NE/n9pyImBDUa2NzbD1Yj1H8sVFtEyS4ohI5rWthYucqnl/jJLAin9GpIB6+HC0LCNDGPLx4CF8Crp77+6123g==",
    };

    /// <summary>What is signed of an installer of that version: one line, with no line break at the end.</summary>
    public static string Manifest(string version, byte[] installer) =>
        $"{ProductId} {version} {Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant()}";

    /// <summary>True if <paramref name="signature"/> is a valid signature of <paramref name="installer"/> as this
    /// program's installer of <paramref name="version"/>.</summary>
    public static bool ValidInstaller(byte[] installer, string version, string? signature) =>
        Valid(Encoding.UTF8.GetBytes(Manifest(version, installer)), signature);

    /// <summary>True if <paramref name="signature"/> is a valid signature of exactly <paramref name="data"/> by one of
    /// <see cref="Keys"/>.</summary>
    public static bool Valid(byte[]? data, string? signature)
    {
        foreach (var k in Keys) if (Valid(data, signature, Convert.FromBase64String(k))) return true;
        return false;
    }

    /// <summary>The same, for one public key (X||Y, 64 bytes).</summary>
    public static bool Valid(byte[]? data, string? signature, byte[]? publicKey)
    {
        try
        {
            if (data == null || string.IsNullOrWhiteSpace(signature) || publicKey == null || publicKey.Length != 64) return false;
            var sig = Convert.FromBase64String(signature.Trim());
            if (sig.Length != 64) return false;
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = publicKey[..32], Y = publicKey[32..] },
            });
            return ecdsa.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch { return false; }
    }
}
