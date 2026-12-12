import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import selfsigned from "selfsigned";

const dir = join(dirname(fileURLToPath(import.meta.url)), "..", "certs");
mkdirSync(dir, { recursive: true });
const attrs = [{ name: "commonName", value: "tablet-audio-relay" }];
const pems = selfsigned.generate(attrs, { days: 825, keySize: 2048, algorithm: "sha256" });
writeFileSync(join(dir, "key.pem"), pems.private);
writeFileSync(join(dir, "cert.pem"), pems.cert);
console.log("已写入 certs/key.pem 与 certs/cert.pem（平板访问 HTTPS 时需要信任或忽略证书警告）");