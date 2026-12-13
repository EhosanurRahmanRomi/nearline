package com.nearline.transfer;

import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import java.math.BigInteger;
import java.net.Socket;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.Principal;
import java.security.PrivateKey;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.Date;
import javax.net.ssl.KeyManager;
import javax.net.ssl.SSLContext;
import javax.net.ssl.X509KeyManager;
import javax.net.ssl.X509TrustManager;
import javax.security.auth.x500.X500Principal;

final class Identity {
    private static final String ALIAS = "nearline-v1";
    final SSLContext context;
    final String fingerprint;

    Identity() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (!store.containsAlias(ALIAS)) {
            long now = System.currentTimeMillis();
            KeyPairGenerator generator = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_RSA, "AndroidKeyStore");
            generator.initialize(new KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN |
                KeyProperties.PURPOSE_VERIFY | KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setKeySize(2048)
                .setDigests(KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512)
                .setSignaturePaddings(KeyProperties.SIGNATURE_PADDING_RSA_PSS, KeyProperties.SIGNATURE_PADDING_RSA_PKCS1)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_RSA_PKCS1)
                .setCertificateSubject(new X500Principal("CN=Nearline"))
                .setCertificateSerialNumber(BigInteger.valueOf(now))
                .setCertificateNotBefore(new Date(now - 86_400_000L))
                .setCertificateNotAfter(new Date(now + 157_680_000_000L))
                .build());
            generator.generateKeyPair();
        }

        X509Certificate certificate = (X509Certificate) store.getCertificate(ALIAS);
        PrivateKey key = (PrivateKey) store.getKey(ALIAS, null);
        if (certificate == null || key == null) throw new CertificateException("Nearline’s device identity is unavailable.");
        fingerprint = fingerprint(certificate);
        context = SSLContext.getInstance("TLS");
        context.init(new KeyManager[]{new DeviceKey(certificate, key)}, new X509TrustManager[]{new LanTrust()}, null);
    }

    static String fingerprint(java.security.cert.Certificate certificate) throws Exception {
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(certificate.getEncoded());
        char[] hex = "0123456789ABCDEF".toCharArray();
        char[] result = new char[digest.length * 2];
        for (int i = 0; i < digest.length; i++) {
            result[i * 2] = hex[(digest[i] >> 4) & 15];
            result[i * 2 + 1] = hex[digest[i] & 15];
        }
        return new String(result);
    }

    private static final class DeviceKey implements X509KeyManager {
        private final X509Certificate certificate;
        private final PrivateKey key;
        DeviceKey(X509Certificate certificate, PrivateKey key) {
            this.certificate = certificate;
            this.key = key;
        }
        public String[] getClientAliases(String type, Principal[] issuers) { return getServerAliases(type, issuers); }
        public String chooseClientAlias(String[] types, Principal[] issuers, Socket socket) {
            for (String type : types) {
                if ("RSA".equals(type)) return ALIAS;
            }
            return null;
        }
        public String[] getServerAliases(String type, Principal[] issuers) {
            return "RSA".equals(type) ? new String[]{ALIAS} : null;
        }
        public String chooseServerAlias(String type, Principal[] issuers, Socket socket) {
            return "RSA".equals(type) ? ALIAS : null;
        }
        public X509Certificate[] getCertificateChain(String alias) {
            return ALIAS.equals(alias) ? new X509Certificate[]{certificate} : null;
        }
        public PrivateKey getPrivateKey(String alias) { return ALIAS.equals(alias) ? key : null; }
    }

    private static final class LanTrust implements X509TrustManager {
        public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
        public void checkClientTrusted(X509Certificate[] chain, String kind) throws CertificateException { require(chain); }
        public void checkServerTrusted(X509Certificate[] chain, String kind) throws CertificateException { require(chain); }
        private static void require(X509Certificate[] chain) throws CertificateException {
            if (chain == null || chain.length == 0) throw new CertificateException("Missing Nearline identity.");
        }
    }
}
