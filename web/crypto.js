// Szyfrowanie haseł w przeglądarce kluczem publicznym agenta (ARCHITEKTURA.md, „Hasła”): WebCrypto RSA-OAEP z SHA-256 –
// to samo co AgentKeys.Encrypt w programie; odszyfrować może tylko agent kluczem prywatnym z Raspberry Pi. Hasło nie
// opuszcza przeglądarki jawnym tekstem i nie da się go potem odczytać z panelu – tylko ustawić na nowo.
// Moduł bez importów (test zgodności z C# ładuje go w Node: tests/web/encrypt.mjs).

/** Najdłuższe hasło: RSA-3072 z OAEP SHA-256 mieści 384 − 2·32 − 2 = 318 bajtów UTF-8 (AgentKeys.MaxPlaintextBytes). */
export const MAX_PASSWORD_BYTES = 318;

function fromBase64(text) {
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}

function toBase64(buffer) {
  let binary = '';
  for (const byte of new Uint8Array(buffer)) binary += String.fromCharCode(byte);
  return btoa(binary);
}

/** Odcisk klucza: pierwsze 16 znaków szesnastkowych SHA-256 z SPKI (jak AgentKeys.Fingerprint i spamkiller.key_fingerprint). */
export async function keyFingerprint(publicKeyBase64) {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', fromBase64(publicKeyBase64)));
  return Array.from(digest, (b) => b.toString(16).padStart(2, '0')).join('').slice(0, 16);
}

/**
 * Szyfruje hasło kluczem agenta: agent = { publicKey (SPKI base64), keyFingerprint } z owner_config. Zwraca { enc, key }
 * do zapisu w bazie. Odcisk liczony tutaj musi zgadzać się z odciskiem z bazy (inaczej klucz jest podmieniony).
 */
export async function encryptPassword(agent, password) {
  if (!agent || !agent.publicKey) throw new Error('Nie ma zarejestrowanego agenta – hasła szyfruje się jego kluczem.');
  const bytes = new TextEncoder().encode(password);
  if (bytes.length === 0) throw new Error('Hasło jest puste.');
  if (bytes.length > MAX_PASSWORD_BYTES) throw new Error(`Hasło jest dłuższe niż ${MAX_PASSWORD_BYTES} bajtów.`);
  const fingerprint = await keyFingerprint(agent.publicKey);
  if (fingerprint !== agent.keyFingerprint) {
    throw new Error('Klucz agenta nie zgadza się ze swoim odciskiem – odśwież stronę; jeśli to wróci, zarejestruj agenta ponownie.');
  }
  const key = await crypto.subtle.importKey('spki', fromBase64(agent.publicKey), { name: 'RSA-OAEP', hash: 'SHA-256' }, false, ['encrypt']);
  const ciphertext = await crypto.subtle.encrypt({ name: 'RSA-OAEP' }, key, bytes);
  return { enc: toBase64(ciphertext), key: fingerprint };
}
