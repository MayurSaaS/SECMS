# SECMS — Smart Event & Crowd Management System (.NET 10 Commercial POC)

A high-throughput, **DPDP Act 2023 & Securiti-ready**, **1–1.5 Crore wristbands/day** architected event & crowd management system built on **.NET 10**.

## Key Capabilities Implemented in POC
1. **Citizen & NRI Registration + Verification Adapters**
   - **Indian Citizens (UID / Aadhaar)**: Verhoeff 12-digit checksum validation + UIDAI Offline e-KYC XML parser + salted SHA-256 deduplication hash.
   - **NRIs / Foreigners (Passport)**: ICAO 9303 2-line MRZ OCR parser with weighted check-digit verification + Passport sandbox adapter.
2. **DPDP Act 2023 & Securiti Compliance Engine**
   - Bilingual Consent Notice (`en` / `hi`) + immutable verifiable Consent Receipts.
   - **Isolated AES-256-GCM PII Vault** (`secms_pii_vault.db`) physically separated from **Zero-PII Core & Crowd Analytics** (`secms_core_analytics.db`).
   - **Data Principal Rights (DSR)** APIs (`Access`, `Correction`, `Erasure`, `ConsentWithdraw`, `Grievance`), Securiti DSPM classification map, Securiti webhook dispatcher, and one-click post-event cryptographic PII purge.
3. **Date & Time-Slot Advance Booking + Signed QR**
   - Atomic capacity reservation + HMAC-SHA256 signed QR tokens + SVG QR code rendering.
4. **Counter Kiosk: QR → Waterproof Reusable RFID Wristband (`IP68`)**
   - Validates QR signature & booking state, binds factory-locked hardware `TID` (`InStock → Active → Returned → Sanitizing → InStock`), supports browser **WebSerial USB/Serial RFID readers** and built-in **Software Simulator**.
5. **Real-Time Movement Tracking, Crowd Simulator & Cumulative Reports**
   - Edge read deduplication + bounded `System.Threading.Channels` pipeline + live SSE/SignalR telemetry + burst simulator + audit-logged missing-person last-seen lookup + JSON/CSV cumulative reports.

## Run Locally
```powershell
dotnet test
dotnet run --project src/SECMS.Api
```
Open `http://localhost:5000` (or the URL printed by Kestrel).
