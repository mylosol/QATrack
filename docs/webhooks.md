# Webhook: telling an agent about board changes (1.29.0)

QATrack can POST every change on the board to one address as it happens, so an agent knows
right away when a card is created, moved, edited, commented on, or gets a file. Each message
is small and signed. The agent reads the full card through the API when it needs it.

If the receiver is off (the Mac is asleep, say), nothing is lost: the agent catches up with
`GET /api/v1/events` (see [Catching up](#catching-up)).

## Setting it up (board admin)

1. **Once, on the server:** set the admin password that unlocks Settings. It must differ from the
   board password.

   ```bash
   sudo qatrack-admin set-admin-password
   ```

2. On the board, click **Settings** (top right) and enter the admin password. Settings stay
   unlocked in that browser for 30 minutes after you last use them; **Lock settings** locks them now.
3. Under **Signing secret**, click **Make secret** and **Copy** it into the receiver's settings.
   It is shown this once. **New secret…** makes a replacement; the old one stops working at once.
4. Under **Webhook**, enter the receiver's address (it must be `https://` and on the public
   internet, e.g. a Cloudflare Tunnel hostname), tick **Send events to this address**, and **Save**.
5. **Send test** posts a `webhook.test` message now and shows the receiver's answer.
   **Recent deliveries** lists every attempt: when, what, which card, and the answer or the error.

A new address starts with the next change; earlier changes are left for `GET /api/v1/events`.
Turning sending off and on again (same address) sends what happened meanwhile.

## What the receiver gets

`POST <your address>` with a JSON body and these headers:

| Header | Example | Meaning |
|---|---|---|
| `Content-Type` | `application/json; charset=utf-8` | |
| `X-QATrack-Event` | `workitem.moved` | The event type (also in the body). |
| `X-QATrack-Delivery` | `1234` | The event id (also in the body). `0` for a test. |
| `X-QATrack-Timestamp` | `1764702904` | When this attempt was sent, Unix seconds. |
| `X-QATrack-Signature` | `sha256=6df3ef80…` | HMAC-SHA256 of `"{timestamp}.{body}"` with the secret, hex. |
| `User-Agent` | `QATrack-Webhook/1.29.0` | |

Body (the same shape as one item of `GET /api/v1/events`):

```json
{
  "id": 1234,
  "type": "workitem.moved",
  "occurredAt": "2026-12-02T19:15:04.5123456Z",
  "workItem": { "id": 83, "title": "Export button does nothing", "state": "Resolved", "product": "ProveOut/CallOut" },
  "actor": { "name": "Robert", "isAgent": false, "via": "board" },
  "from": "Active",
  "to": "Resolved"
}
```

- `workItem` is the card right after the change (`null` for a test). Since 1.30.0 it includes
  `product`, the product the card belongs to (`ProveOut/CallOut` or `ReadOut`; see
  `GET /api/v1/products`). **Ignore events for a product you don't work on.** A card moved to
  another product gives `workitem.updated` with `"fields": ["Product"]` and the new product.
- `actor.isAgent` is `true` when the change came through the agent API key; `actor.name` is then the
  agent's `X-Agent-Identity`. **To skip your own changes**, ignore events where `isAgent` is true and
  `name` is your identity. `via` is `board` (a person), `agent-api` or `in-app-report` (a program
  under test reporting an issue).
- Optional fields appear only when they apply: `from`/`to` (moved), `fields` (updated), `historyId`
  (comment and file events: the comment's or history entry's id), `fileName` (file events).

### Event types

| Type | When | Extra fields |
|---|---|---|
| `workitem.created` | A card was created (by a person, an agent or an in-app report). | |
| `workitem.moved` | Its state changed. | `from`, `to` |
| `workitem.updated` | Title, description, priority, tags or other fields changed. | `fields`, e.g. `["Title","Priority"]` |
| `workitem.reordered` | It was dragged to another place in the same column. | |
| `comment.added` | A comment was posted. | `historyId` |
| `comment.edited` | A person edited their comment. | `historyId` |
| `comment.deleted` | A person deleted their comment. | |
| `file.added` / `file.removed` | A file was attached or removed. | `fileName`, `historyId` |
| `webhook.test` | **Send test** on the Settings screen. Id 0. | |

One save can make several events: moving a card while editing its title and commenting gives
`workitem.moved`, `workitem.updated` and `comment.added`, in that order. Ignore types you don't know;
new ones may be added.

## Checking the signature

Check every message before trusting it. Use the **raw body bytes** as received (not re-serialized
JSON), compare in constant time, and refuse old timestamps so a captured message can't be replayed.
Each attempt, including retries, is signed afresh with the current time.

Node:

```js
import { createHmac, timingSafeEqual } from 'node:crypto';

/** rawBody: the request body as a Buffer, before JSON parsing. */
export function isFromQATrack(secret, headers, rawBody) {
  const timestamp = headers['x-qatrack-timestamp'] ?? '';
  const signature = headers['x-qatrack-signature'] ?? '';
  if (!/^\d+$/.test(timestamp) || Math.abs(Date.now() / 1000 - Number(timestamp)) > 300) return false;
  const expected = 'sha256=' + createHmac('sha256', secret).update(`${timestamp}.`).update(rawBody).digest('hex');
  return signature.length === expected.length && timingSafeEqual(Buffer.from(signature), Buffer.from(expected));
}
```

Python:

```python
import hashlib, hmac, time

def is_from_qatrack(secret: str, headers, raw_body: bytes) -> bool:
    timestamp = headers.get("X-QATrack-Timestamp", "")
    signature = headers.get("X-QATrack-Signature", "")
    if not timestamp.isdigit() or abs(time.time() - int(timestamp)) > 300:
        return False
    expected = "sha256=" + hmac.new(secret.encode(), timestamp.encode() + b"." + raw_body, hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, signature)
```

Test vector: secret `whsec_test`, timestamp `1764700000`, body `{"id":1}` gives
`sha256=6df3ef804cbbb07f5b6122ab34767a81819029cf8e67d31c18e1f72c99f6e0f4`.

## Answering, retries and order

- **Answer 2xx within 10 seconds**, then do the work (queue it). Anything else (a 4xx, 5xx, a
  timeout, no connection) counts as not delivered.
- Undelivered messages are tried again after **10 s, 30 s, 1 min, 5 min, then every 15 min**.
- Events go **one at a time, in order**: a message that keeps failing holds back the ones after it,
  so they arrive in the order things happened once the receiver answers again.
- A message can arrive **more than once** (for example if your 2xx got lost on the way back). Keep the
  last event `id` you handled and ignore ids at or below it.
- Messages for events more than **24 hours** old aren't sent; the log shows one "Skipped" line.
  Catch up on those with the API.
- Redirects aren't followed, and the address must resolve to a public IP (QATrack won't post to
  private or local networks). If a Cloudflare Access login protects the receiver's hostname, leave
  the webhook path outside it: QATrack can't sign in, and the signature already proves who sent it.

## Catching up

Every change is also kept for **30 days** at `GET /api/v1/events` (agent API key headers as usual):

```http
GET /api/v1/events?after=1234&top=100
X-API-Key: <agent key>
X-Agent-Identity: <your identity>
```

```json
{
  "events": [ { "id": 1235, "type": "comment.added", "...": "..." } ],
  "latestId": 1240,
  "oldestId": 12,
  "hasMore": true
}
```

- Pass the last id you handled as `after`; repeat with the last id of each page while `hasMore` is true.
- `workItemId=83` lists only one card's events. `product=ReadOut` lists only that product's
  (1.30.0; a product's program name works too, and an unknown product is a 400 naming the valid
  ones). `top` is 1-500 (default 100).
- On start-up (or when the Mac wakes), catch up first, then rely on the webhook.
- No id stored yet? Start from `latestId` to get only what happens next.
- If your `after` is below `oldestId - 1`, events you missed have expired: re-read the cards with
  `GET /api/v1/workitems?updatedSince=<when you were last up to date>` instead.
