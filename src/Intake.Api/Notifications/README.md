# Notifications

`AddIntakeNotifications` registers `OutboxDispatcher`, the `Intake.Webhook` HTTP client, and the background `OutboxWorker`. `Notifications:Enabled=false` disables the worker loop without disabling event writes or single-event dispatch through `TryDispatchOneAsync(corporationId)` in tests.

- A conditional SQL claim assigns one 30-second lease per event. Only the lease token holder can record the outcome. Another worker can reclaim the event after the lease expires. HTTP runs outside the transaction.
- Each call times out after five seconds. HTTP 2xx is success; all other statuses and transport errors count as failures. Retry delays are 2, 4, 8, and 16 seconds. After the fifth failure, the row remains `Failed`. An event with no URL is kept as `NotApplicable`.
- Delivery order is not guaranteed for an individual request. If the worker crashes after the receiver accepts a webhook but before it records the outcome, the receiver may see the same `eventId` again. Worker shutdown does not consume an attempt.
- A replica supports up to eight active deliveries and at most one per corporation in that process. The starting corporation rotates after each event. A stuck webhook does not stop deliveries to other corporations unless every slot is occupied.
- The worker uses an injected UTC `TimeProvider`; multiple replicas assume synchronized clocks. In production, restrict allowed destinations and outbound connections. The worker deliberately omits webhook URLs and payloads from logs.
