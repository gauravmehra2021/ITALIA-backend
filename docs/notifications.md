# Real-time notifications

Notifications are **saved first, then delivered live**. MongoDB is the source of truth; SignalR is only the
fast path. A student who is offline loses nothing: the apps reload the list and unread count from the API on
every (re)connect.

```text
course / lesson / assignment / material events ─┐
announcements (admin panel)                     ├─► NotificationService.SendAsync
class start alerts, old /send endpoint ─────────┘      1. skip recipients who already have the same DedupKey
                                                       2. save one Notification per recipient (MongoDB)
                                                       3. hand the saved copies to every INotificationChannel
                                                            └─ SignalRNotificationChannel → group "user:{id}" only
                                                            └─ (later) FcmNotificationChannel → device push
```

| Piece | File |
|---|---|
| Entity (extended), broadcast entity | `SSeuropa.Domain/Entities/ProgressEntities.cs` (`Notification`, `NotificationBroadcast`) |
| Enums | `SSeuropa.Domain/Enums/PlatformEnums.cs` (`NotificationType` + Course/Lesson/Assignment/Material, `NotificationAudience`) |
| Core service (send, read, delete, page) | `SSeuropa.Application/Services/NotificationService.cs` |
| Who receives what | `SSeuropa.Application/Services/NotificationAudienceService.cs` |
| Automatic events | `SSeuropa.Application/Services/NotificationEvents.cs` |
| Announcements, history, audience options | `SSeuropa.Application/Services/AnnouncementService.cs` |
| Delivery abstraction | `SSeuropa.Application/Interfaces/INotificationChannel.cs` |
| Hub + SignalR channel | `SSeuropa.Api/Realtime/NotificationsHub.cs`, `SignalRNotificationChannel.cs` |
| REST | `SSeuropa.Api/Controllers/NotificationsController.cs`, mobile routes in `MobileV1Controller.cs` |
| Deadline reminders (scheduled) | `SSeuropa.Infrastructure/Background/AssignmentDeadlineReminderService.cs` |
| Tests | `SSeuropa.Tests/Api/NotificationTests.cs` |

## Database

Collection `notifications` (existing, new fields added — old documents keep working):

| Field | Meaning |
|---|---|
| `UserId` | recipient (always one person) |
| `Title`, `Message`, `Type` | content; `Type` is stored as a string |
| `IsRead`, `ReadAtUtc` | read state |
| `SenderUserId`, `SenderName` | who caused it (null for system/scheduled) |
| `RelatedEntityType`, `RelatedEntityId`, `CourseId` | what to open: `Course`, `Lesson`, `Unit`, `Assignment`, `Material`, `Class` |
| `BroadcastId` | the announcement it belongs to (statistics) |
| `DedupKey` | e.g. `lesson:{id}`; unique per recipient |
| `Metadata` | small extra values, e.g. `dueAtUtc` |
| `IsDeleted`, `DeletedAtUtc` | delete = hide (keeps read statistics right) |

Indexes (created automatically on startup by `MongoDbContext.EnsureIndexesAsync`):

- `user_list`: `{ UserId: 1, IsDeleted: 1, CreatedAtUtc: -1 }` — lists and history
- `user_unread`: `{ UserId: 1, IsRead: 1, IsDeleted: 1 }` — unread count
- `user_dedup`: `{ UserId: 1, DedupKey: 1 }` **unique**, partial (only rows with a key)
- `broadcast`: `{ BroadcastId: 1 }` partial — read statistics
- `assignments`: `{ DueDateUtc: 1 }` — reminder scan

New collection `notification_broadcasts` (one row per announcement): sender, title, message, type, audience,
audience description, recipient count, `ClientRequestId` (unique per sender — a double click doesn't send twice).

> Older rows with `UserId = null` (the earlier "for everyone" idea) are no longer shown to anybody: every
> notification now belongs to exactly one person.

## Automatic notifications

| When | Who | Dedup key |
|---|---|---|
| Course becomes **Published** (create, edit, status change) | students who can open it | `course-published:{courseId}` |
| Published course edited with *"Tell this course's students"* ticked | its students | none |
| A course opens for a student (batch got the course / student joined the batch) | that student | `course-available:{courseId}` |
| A lesson goes live (published, or its module video gets a video) | course students | `lesson:{lessonId}` |
| A unit (chapter) is published | course students | `unit:{unitId}` |
| "Publish all" on a course | course students, one notification | `course-content:{courseId}:{yyyyMMdd}` |
| Assignment created | course students | `assignment:{id}` |
| Assignment due within 24 h (scheduled job) | course students who haven't submitted | `assignment-due:{id}` |
| Assignment graded | that student | none |
| Material added | course students | `material:{id}` |

"Students who can open a course" = students in a batch that has the course, students actively enrolled, or
every student if the course is *open to all* — the same rule as `CourseAccessService`. Suspended, disabled and
removed accounts never receive notifications. Only published content is announced. A failing notification never
fails the change that caused it (it is logged).

## REST API

All responses use the usual `{ success, message, data, errors }` envelope. The recipient is **always** the
signed-in user; another person's notification id answers **404** (same as a missing id).

| Method & path | Who | Description |
|---|---|---|
| `GET /api/notifications` | anyone signed in | my latest 50, newest first |
| `GET /api/notifications/history?page=1&pageSize=20&unreadOnly=false` | anyone | paged history (`pageSize` 1–100) → `{ items, page, pageSize, totalCount, totalPages }` |
| `GET /api/notifications/unread-count` | anyone | `{ unreadCount }` |
| `GET /api/notifications/{id}` | anyone | one of mine |
| `POST /api/notifications/{id}/read` | anyone | → `{ affected, unreadCount }` |
| `POST /api/notifications/read-all` | anyone | → `{ affected, unreadCount }` |
| `DELETE /api/notifications/{id}` | anyone | → `{ affected, unreadCount }` |
| `DELETE /api/notifications/read` | anyone | delete all my read ones |
| `POST /api/notifications/announcements` | team, Notifications = Full | send an announcement (below) |
| `GET /api/notifications/announcements?page=1&pageSize=10` | team, Notifications ≥ View | sent announcements with `deliveredCount`, `readCount` (Admins: all; others: own) |
| `GET /api/notifications/audience` | team, Notifications = Full | students / courses / batches / roles the caller may target |
| `POST /api/notifications/send` | team | older endpoint (one user or one role), kept for compatibility |

Send an announcement:

```json
POST /api/notifications/announcements
{
  "title": "Speaking class moved to 18:00",
  "message": "Bring your workbook.",
  "audience": "AllStudents | Students | Course | Batch | Role",
  "type": "Announcement",
  "studentIds": ["…"],          // audience = Students (max 1000)
  "courseId": "…",              // audience = Course
  "batchId": "…",               // audience = Batch
  "targetRole": "Mentor",       // audience = Role (Admins only: User, Mentor, Staff; Super Admin also Admin)
  "clientRequestId": "uuid"     // optional; repeating it returns alreadySent = true
}
→ { "broadcastId": "…", "sentCount": 42, "targetDescription": "Students of Capitolo 1", "alreadySent": false }
```

Teachers reach only **their own students** (students of the batches they lead and of courses assigned to them)
unless the Super Admin gave them full *Students* access. Validation: title ≤ 120, message ≤ 2000 characters.

Mobile (raw JSON, no envelope), under `/api/v1/students/me/notifications`:
`GET` (latest 50, or `?page=&pageSize=`), `GET /unread-count`, `POST /{id}/read`, `POST /read-all`,
`DELETE /{id}`. Items keep the old `category` values (`class | test | announcement | security`) for installed
app versions and add `kind`, `relatedEntityType`, `relatedEntityId`, `courseId`.

## SignalR

- URL: `https://api.sseuropa.com/hubs/notifications` (local: `http://localhost:5080/hubs/notifications`)
- Auth: the normal access token. `Authorization: Bearer …`, or `?access_token=…` (WebSockets / SSE, where
  browsers can't set headers). The query token is accepted **only** on `/hubs/notifications`.
- On connect the server checks the account is active, still has the token's role and wasn't signed out, then
  adds the connection to `user:{id}`, `role:{Role}` (+ `role:team` for team members) and, for students,
  `course:{id}` for every course they can open. There are no client "join group" methods.
- The connection closes when the token expires (`CloseOnAuthenticationExpiration`); clients reconnect with a
  fresh token. Keep-alive 15 s, client timeout 40 s. Transports: WebSockets, SSE, long polling.
- Server → client events (JSON, enums as strings):
  - `notificationReceived` — the saved `NotificationDto` (`id, title, message, type, isRead, createdAtUtc,
    relatedEntityType, relatedEntityId, courseId, senderName, …`). Sent to the recipient's user group only.
  - `unreadCountChanged` — `{ unreadCount }` after read / delete (keeps other tabs and devices in sync).
  - `courseUpdated` — `{ courseId }` to the course group when its content changes (no private data).
- Client → server: `GetUnreadCount()` → `{ unreadCount }`; `RefreshSubscriptions()` → re-reads the caller's
  course groups (e.g. after a batch change).
- One API instance keeps connections in memory. If the API ever runs on several servers, add a SignalR
  backplane (Redis) so a send on one server reaches connections on another.

## System pop-ups (Web Push)

Students can turn on pop-ups per computer (Notifications page or the bell dropdown → *Turn on*). Then every
saved notification is also pushed to that browser, and the student portal's service worker (`public/sw.js`) shows
a system pop-up when the portal is not in front — in another tab, minimised, or **closed** (the browser must be
running). Clicking it opens the related course / lesson / live classes page.

- Server: `WebPushNotificationChannel` (queues) → `WebPushDispatcher` (background, 8 at a time) → the browser's
  push service (Google / Mozilla / Microsoft / Apple). Payload: id, title, body (≤ 300 chars), type, related ids. TTL 24 h.
- Browsers the push service reports as gone (404/410) are removed. Collection `web_push_subscriptions`
  (unique `Endpoint`, index `UserId`). A shared computer moves to whoever signs in next; sign-out removes it.
- Only endpoints on the real push services are accepted (no arbitrary URLs).
- Without VAPID keys Web Push is off; the portal then shows pop-ups itself while it is open in some tab.

| Method & path | Description |
|---|---|
| `GET /api/notifications/push/config` | `{ enabled, publicKey }` |
| `POST /api/notifications/push/subscribe` | `{ endpoint, keys: { p256dh, auth }, userAgent? }` |
| `POST /api/notifications/push/unsubscribe` | `{ endpoint }` |

Settings (secrets — put them in `/etc/sseuropa/api.env` on the VPS, never in git):

```
WebPush__PublicKey=…
WebPush__PrivateKey=…
WebPush__Subject=mailto:info@sseuropa.com
```

Generate a key pair once with `npx web-push generate-vapid-keys`. Changing the keys later means every browser
has to turn pop-ups on again.

## Configuration

No new required settings. Optional (environment variables use `__`):

| Setting | Default | |
|---|---|---|
| `Notifications__DeadlineRemindersEnabled` | `true` | turn the reminder job off |
| `Notifications__DeadlineReminderHours` | `24` | remind when the deadline is within this many hours |
| `Notifications__ReminderScanMinutes` | `30` | how often the job looks |

Existing settings used: `Jwt__Key`, `Jwt__Issuer`, `Jwt__Audience`, `Jwt__AccessTokenMinutes`,
`ConnectionStrings__MongoDb`, `Cors__Origins__*` (the hub uses the same CORS policy; clients don't send cookies).

## Nginx (Hostinger VPS)

The API is proxied by nginx to `127.0.0.1:5000`. WebSockets need HTTP/1.1 and the `Upgrade`/`Connection`
headers; SSE and long polling need buffering off. Nothing else in the existing config changes.

1. Once, in the `http {}` context — a new file `/etc/nginx/conf.d/sseuropa-websocket.conf`
   (skip if `grep -rn connection_upgrade /etc/nginx/` already finds a `map`):

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}
```

2. In the existing `server { … server_name api.sseuropa.com; … }` block (the HTTPS one, `listen 443 ssl`),
   **above** the existing `location / { … }`:

```nginx
    # Live notifications (SignalR). Must come before "location /".
    location /hubs/ {
        proxy_pass http://127.0.0.1:5000;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header X-Forwarded-Host $host;

        # Idle WebSockets get a keep-alive every 15 s; allow generous gaps.
        proxy_read_timeout 120s;
        proxy_send_timeout 120s;
        proxy_connect_timeout 10s;

        # Server-Sent Events / long polling fallbacks must not be buffered.
        proxy_buffering off;
        proxy_cache off;

        # The access token travels in the query string on WebSockets: keep it out of the access log.
        access_log off;
    }
```

## Deploying

Same recipe as other backend releases (package without `appsettings*.json`):

```bash
# On your PC (Git Bash), in ITALIA-backend
dotnet publish backend/SSeuropa.Api -c Release -o publish
rm -f publish/appsettings*.json
tar --force-local -czf deploy-backend-notifications.tar.gz -C publish .
# upload deploy-backend-notifications.tar.gz to /tmp on the VPS (FileZilla)
```

```bash
# On the VPS (one at a time)
mongodump --db sseuropa --out /root/db-backup-$(date +%F)
cp -a /var/www/sseuropa-api /var/www/sseuropa-api-backup-$(date +%F)
sudo systemctl stop sseuropa-api
sudo tar -xzf /tmp/deploy-backend-notifications.tar.gz -C /var/www/sseuropa-api
sudo chown -R www-data:www-data /var/www/sseuropa-api
sudo systemctl start sseuropa-api
sudo journalctl -u sseuropa-api -n 60 --no-pager

# nginx
grep -rn connection_upgrade /etc/nginx/            # map already there? then skip the next command
sudo nano /etc/nginx/conf.d/sseuropa-websocket.conf # paste the map block
grep -ln "api.sseuropa.com" /etc/nginx/sites-enabled/*   # the API's server file
sudo cp /etc/nginx/sites-available/<that-file> /root/nginx-<that-file>-$(date +%F).bak
sudo nano /etc/nginx/sites-available/<that-file>   # add "location /hubs/ { … }" above "location /"
sudo nginx -t && sudo systemctl reload nginx

# check (expects 401 without a token — that means the hub is reachable through nginx)
curl -s -o /dev/null -w "%{http_code}\n" -X POST "https://api.sseuropa.com/hubs/notifications/negotiate?negotiateVersion=1"
```

Front-ends: rebuild and upload `dist` as usual (`npm run build` in ITALIA-ADMIN and ITALIA-STUDENT); no new
environment variables. The native app needs a new build (`@microsoft/signalr` added).

## Testing

Automated: `dotnet test backend/SSeuropa.slnx` — `NotificationTests` covers course targeting, privacy
(404 on other people's ids), paging / mark-all / delete, teacher limits, idempotent sends, lesson and assignment
events, deadline reminders, live delivery over SignalR to the right person only, offline → reconnect, and hub
authentication (including the query token being accepted only on the hub path).

Manual:
1. Student signed in on the portal, admin on the Notifications page. Send to *All students* → the student sees
   a toast and the bell count goes up without refreshing.
2. Close the student tab, send again, reopen → the notification is there and counted as unread.
3. Two students in different batches: send to one batch → only that batch's student gets it.
4. Students in different courses: publish a lesson in one course → only that course's students get "New lesson".
5. Mark one read → badge drops by one; *Sent announcements* shows `1 read`.
6. Turn off Wi-Fi for a minute (bell shows an amber/grey dot), send something, turn it on → it appears.
7. With a student token, `GET /api/notifications/{another student's id}` → 404.
