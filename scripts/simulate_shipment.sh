#!/usr/bin/env bash
# =============================================================================
# simulate_shipment.sh
# End-to-end demo: generates an Ed25519 sensor keypair, registers the device,
# creates a shipment, sends signed normal + excursion + recovery readings,
# flushes the Merkle batch, and verifies the condition passport & breaches.
# =============================================================================

set -euo pipefail

if [[ -f .env.contracts ]]; then
  # shellcheck disable=SC1091
  source .env.contracts
fi

API="${API_URL:-http://localhost:5000}"
SHIPMENT_ID="DEMO-$(date +%s)"
DEVICE_ID="SENSOR-DEMO-01"
echo "=== FrostLedger End-to-End Demo ==="
echo "Shipment ID: $SHIPMENT_ID"
echo "API: $API"
echo ""

# ── Step 0: Generate Ed25519 sensor keypair & register device ────────────────

KEYS_JSON=$(node -e '
const crypto = require("crypto");
const { publicKey, privateKey } = crypto.generateKeyPairSync("ed25519");
const spki = publicKey.export({ type: "spki", format: "der" });
const rawPub = spki.subarray(spki.length - 32).toString("base64");
const privPem = privateKey.export({ type: "pkcs8", format: "pem" });
console.log(JSON.stringify({ rawPub, privPem }));
')

PUB_B64=$(echo "$KEYS_JSON" | node -e 'let d="";process.stdin.on("data",c=>d+=c);process.stdin.on("end",()=>console.log(JSON.parse(d).rawPub))')
PRIV_PEM=$(echo "$KEYS_JSON" | node -e 'let d="";process.stdin.on("data",c=>d+=c);process.stdin.on("end",()=>console.log(JSON.parse(d).privPem))')

echo "0. Registering Ed25519 sensor device $DEVICE_ID..."
curl -s -f -X POST "$API/api/v1/ingest/devices" \
  -H "Content-Type: application/json" \
  -d "{\"deviceId\": \"$DEVICE_ID\", \"publicKeyBase64\": \"$PUB_B64\"}" | jq .

# ── Step 1: Register shipment ─────────────────────────────────────────────────

echo ""
echo "1. Registering shipment on-chain..."
curl -s -f -X POST "$API/api/v1/shipments" \
  -H "Content-Type: application/json" \
  -d "{
    \"shipmentId\": \"$SHIPMENT_ID\",
    \"productHash\": \"$(echo -n "$SHIPMENT_ID" | sha256sum | cut -d' ' -f1)\",
    \"manufacturerAddress\": \"GC5WNVE2BRYAMXWNMTRJ3U3JHRPXSYHQDTHHYZ4VWLUZTWR2DE2OOQSS\",
    \"tempMinCelsius\": 2,
    \"tempMaxCelsius\": 8,
    \"humidityMaxPercent\": 85
  }" | jq .

send_signed_reading() {
  local temp="$1"
  local hum="$2"
  local payload_json
  payload_json=$(PRIV_PEM="$PRIV_PEM" node -e '
    const crypto = require("crypto");
    const readingId = crypto.randomUUID();
    const shipmentId = process.argv[1];
    const deviceId = process.argv[2];
    const temp = Number(process.argv[3]);
    const hum = Number(process.argv[4]);
    const ts = new Date().toISOString().replace("Z", "0000+00:00");
    const canonical = `${readingId}:${shipmentId}:${ts}:${temp.toFixed(4)}:${hum.toFixed(4)}`;
    const sig = crypto.sign(null, Buffer.from(canonical, "utf8"), process.env.PRIV_PEM).toString("base64");
    console.log(JSON.stringify({
      readingId,
      shipmentId,
      legId: "LEG-001",
      deviceId,
      timestamp: ts,
      temperatureCelsius: temp,
      humidityPercent: hum,
      deviceSignatureBase64: sig
    }));
  ' "$SHIPMENT_ID" "$DEVICE_ID" "$temp" "$hum")

  curl -s -f -X POST "$API/api/v1/ingest/reading" \
    -H "Content-Type: application/json" \
    -d "$payload_json" > /dev/null
}

# ── Step 2: Simulate normal readings ─────────────────────────────────────────

echo ""
echo "2. Sending signed normal readings (4°C, 60% humidity)..."
for _ in $(seq 1 5); do
  send_signed_reading 4.0 60.0
  echo -n "."
  sleep 0.2
done
echo " done"

# ── Step 3: Simulate excursion readings ───────────────────────────────────────

echo ""
echo "3. Simulating signed temperature excursion (12°C — above 8°C max)..."
for _ in $(seq 1 3); do
  send_signed_reading 12.0 62.0
  echo -n "!"
  sleep 0.2
done
echo " done"

# ── Step 4: Resume normal & flush Merkle batch ────────────────────────────────

echo ""
echo "4. Resuming normal readings and flushing Merkle batch..."
for _ in $(seq 1 3); do
  send_signed_reading 5.0 61.0
  echo -n "."
  sleep 0.2
done
echo " done"

curl -s -f -X POST "$API/api/v1/shipments/flush" | jq .

# ── Step 5: Fetch passport & breaches ─────────────────────────────────────────

echo ""
echo "5. Fetching condition passport..."
curl -s -f "$API/api/v1/shipments/$SHIPMENT_ID/passport" | jq '{
  shipmentId: .shipmentId,
  isIntact: .isIntact,
  mktCelsius: .mktCelsius,
  batchCount: (.batches | length),
  legCount: (.custodyLegs | length)
}'

echo ""
echo "6. Fetching recorded breaches..."
curl -s -f "$API/api/v1/shipments/$SHIPMENT_ID/breaches" | jq .

echo ""
echo "=== Demo complete ==="
echo "View the condition passport at:"
echo "  http://localhost:4200/passport/$SHIPMENT_ID"
