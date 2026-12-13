# Google posts (Google → Posts)

Two posts a week on the doctor's Google Business Profile (Monday and Thursday at 10:00 India time unless changed).

- **Plan:** "Plan next 4 weeks" switches the feature on. After that a background job keeps two weeks planned, picking
  topics by season from `GPostTopics.Bank`, each with the search it answers and the website page its Learn more button opens.
- **Write:** Vita (Groq) writes the card headline, three points and the post text, one post per 10-minute run, for posts
  due within ten days. Anyone with Social edit can change the words or press "Write with Vita".
- **Pictures:** the 1200 × 900 info card and the 8-second 1080 × 1920 animation are drawn in the browser from the post's
  words (`gpostArt.ts`): diagrams only, no photo of the doctor (NMC, 6 Oct 2026). The animation is recorded with
  MediaRecorder as MP4 where the browser can (Chrome, Safari), else WebM, which Google does not take.
- **Approve:** someone with Website: review approves; the card is made again, the animation if missing or changed, and the
  post is scheduled in Social → Publish for its day and time. Send back takes a note.
- **After it goes up:** the job marks it live (or failed with Google's reason) and adds the MP4 animation to the profile's
  photos and videos through the Business Profile media API.

Plans live in the app setting `google.posts` (JSON); each post's text, picture and schedule are a Social → Publish post
with the topic "Google post". Hindi posts are sent to Google with language code `hi`.
