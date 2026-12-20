# Postman: verify Damage Assessment Intake locally

- [Collection v2.1](DamageAssessment.postman_collection.json): 21 requests covering `/health`, `/ready`, OpenAPI, and all six business endpoints.
- [Environment](DamageAssessment.Local.postman_environment.json): the Compose URL `http://127.0.0.1:8080` and demo-only keys for insurers A and B.

1. From the repository root, run `docker compose up --build -d`. Wait for `http://127.0.0.1:8080/ready` to return `200`; `503` means SQL or the migrations are not ready.
2. In Postman Desktop, **Import** both JSON files and select **Damage Assessment Intake — Compose Local**. If the host is running through `dotnet run` on port `5080`, set `baseUrl=http://127.0.0.1:5080` without a trailing slash.
3. Choose **Run collection** and run it once, in order: **Service checks**, then **Business flow**. If running the requests manually, start the **Business flow** folder with **01 Create a new request**. Later requests reuse the ID, ETag, and cursor.

The business flow covers creation (`201`), an equivalent replay (`200`), a conflicting replay (`409`), negative responses (`400/401/404/428/412`), adding a photo, the `Start → Complete` transitions, replay after mutations, history, and two pages of results. The 4xx responses are expected; use **Test Results**, not just the HTTP status color, to confirm success.

Each run clears temporary variables, generates new external IDs, and sets the incident date to yesterday in UTC. A successful run leaves two synthetic records in the local database. Do not run iterations in parallel or add live keys. The script accepts only loopback URLs. The collection does not replace SQL, race, or webhook tests.
