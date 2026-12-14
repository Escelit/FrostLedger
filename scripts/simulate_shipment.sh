#!/usr/bin/env bash
# =============================================================================
# simulate_shipment.sh
# End-to-end demo: creates a shipment, simulates sensor readings including
# a temperature excursion, triggers a breach, and shows the insurance payout.
#
# Requires: .env.contracts to exist (run deploy_contracts.sh first)
#           DEPLOYER_SECRET env var set
#           curl and jq installed
# =============================================================================

set -euo pipefail

source .env.contracts 2>/dev/null || {
  echo "ERROR: .env.contracts not found. Run ./scripts/deploy_contracts.sh first."
  exit 1
}

API="${API_URL:-http://localhost:5000}"
SHIPMENT_ID="DEMO-$(date +%s)"
echo "=== FrostLedger End-to-End Demo ==="
echo "Shipment ID: $SHIPMENT_ID"
echo "API: $API"
echo ""

# ── Step 1: Register shipment ─────────────────────────────────────────────────

echo "1. Registering shipment on-chain..."
curl -s -X POST "$API/api/v1/shipments" \
  -H "Content-Type: application/json" \
  -d "{
    \"shipmentId\": \"$SHIPMENT_ID\",
    \"productHash\": \"$(echo -n "$SHIPMENT_ID" | sha256sum | cut -d' ' -f1)\",
    \"manufacturerAddress\": \"GDEMO000000000000000000000000000000000000000000000000000\",
    \"tempMinCelsius\": 2,
    \"tempMaxCelsius\": 8,
    \"humidityMaxPercent\": 85
  }" | jq .

# ── Step 2: Simulate normal readings ─────────────────────────────────────────

echo ""
echo "2. Sending normal readings (4°C, 60% humidity)..."
for i in $(seq 1 10); do
  curl -s -X POST "$API/api/v1/ingest/reading" \
    -H "Content-Type: application/json" \
    -d "{
      \"readingId\": \"$(uuidgen)\",
      \"shipmentId\": \"$SHIPMENT_ID\",
      \"legId\": \"LEG-001\",
      \"deviceId\": \"SENSOR-DEMO-01\",
      \"timestamp\": \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\",
      \"temperatureCelsius\": 4.0,
      \"humidityPercent\": 60.0,
      \"deviceSignatureBase64\": \"DEMO_SIG\"
    }" > /dev/null
  echo -n "."
  sleep 0.2
done
echo " done"

# ── Step 3: Simulate excursion readings ───────────────────────────────────────

echo ""
echo "3. Simulating temperature excursion (12°C — above 8°C max)..."
for i in $(seq 1 5); do
  curl -s -X POST "$API/api/v1/ingest/reading" \
    -H "Content-Type: application/json" \
    -d "{
      \"readingId\": \"$(uuidgen)\",
      \"shipmentId\": \"$SHIPMENT_ID\",
      \"legId\": \"LEG-001\",
      \"deviceId\": \"SENSOR-DEMO-01\",
      \"timestamp\": \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\",
      \"temperatureCelsius\": 12.0,
      \"humidityPercent\": 62.0,
      \"deviceSignatureBase64\": \"DEMO_SIG\"
    }" > /dev/null
  echo -n "!"
  sleep 0.2
done
echo " done"

# ── Step 4: Resume normal ─────────────────────────────────────────────────────

echo ""
echo "4. Resuming normal readings..."
for i in $(seq 1 5); do
  curl -s -X POST "$API/api/v1/ingest/reading" \
    -H "Content-Type: application/json" \
    -d "{
      \"readingId\": \"$(uuidgen)\",
      \"shipmentId\": \"$SHIPMENT_ID\",
      \"legId\": \"LEG-001\",
      \"deviceId\": \"SENSOR-DEMO-01\",
      \"timestamp\": \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\",
      \"temperatureCelsius\": 5.0,
      \"humidityPercent\": 61.0,
      \"deviceSignatureBase64\": \"DEMO_SIG\"
    }" > /dev/null
  echo -n "."
  sleep 0.2
done
echo " done"

# ── Step 5: Fetch passport ────────────────────────────────────────────────────

echo ""
echo "5. Fetching condition passport..."
sleep 2  # give batch commit time to process
curl -s "$API/api/v1/shipments/$SHIPMENT_ID/passport" | jq '{
  shipmentId: .shipmentId,
  isIntact: .isIntact,
  mktCelsius: .mktCelsius,
  batchCount: (.batches | length),
  legCount: (.custodyLegs | length)
}'

# ── Step 6: Passport URL ──────────────────────────────────────────────────────

echo ""
echo "=== Demo complete ==="
echo "View the condition passport at:"
echo "  http://localhost:4200/passport/$SHIPMENT_ID"
echo ""
echo "If the AnomalyDetector detected the excursion, the passport will show"
echo "isIntact: false and a breach record will be in BreachOracle."
