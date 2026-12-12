# Brand Studio

The CRM's **Brand Studio** page (Network → Brand Studio) answers the questions patients really ask, in the doctor's own name, approved by him, and spreads each answer to every channel with a tracked link. For the first organisation the doctor is Dr Md Taquedis Noori; an admin can change the name and title (`PUT /api/v1/brand/settings`).

## The path of an answer

Question found → Answer written (with Vita's help) → Sent for approval → **Doctor approves** → website article (approved, ready to publish) + Social → Publish draft → scheduled and posted → leads counted per channel.

- **Questions** are gathered every morning (and with *Find questions*) from searches in Keywords, WhatsApp, Instagram and Messenger messages people sent, field agents' lead notes and Google reviews. Phone numbers, emails, links and known patient names are taken out first. Questions that read the same are merged and counted. Quora, Reddit and YouTube questions are added by hand.
- **Write**: a title for his website, the answer in English (Hindi, Bengali and Urdu copies by *Translate*), and a version for LinkedIn, Facebook, Instagram, Google Business Profile, Quora, Reddit, Substack and a YouTube Short script. Saves by itself.
- **NMC check**: flags "best", promised results, price offers, patient stories and comparisons (NMC guidelines of 6 October 2026), and *Check claims* lists medical claims for the doctor to confirm. It explains; it never changes his words.
- **Approvals**: one card at a time, made for a phone. Approve, or send back with a note. Approving needs **Website: review** (edit), the same right that approves medical articles. Any change after sending needs sending again.
- **On approval** NexMarket makes:
  1. the website article in Manage website, approved by the person who approved the answer, ready for the publisher;
  2. a tracked link for the article's page;
  3. a Social → Publish draft with each channel's own words and the doctor's line under each. Connected platforms post by themselves once it is scheduled; Quora, Reddit and Substack (and anything not connected) wait in *Waiting for you* to be posted by hand. Nothing is posted by approving.
- **Channels**: which profiles are connected, and leads and patients from approved answers per channel.

## LinkedIn as his own profile

Social → Setup → LinkedIn → **Post as**: the company page (needs LinkedIn's Community Management API approval) or one person's own profile. For a profile, the LinkedIn app needs the products *Share on LinkedIn* and *Sign In with LinkedIn using OpenID Connect*; Connect while signed in as the doctor. LinkedIn asks to sign in again every 60 days.

## Platforms without a posting API

Reddit closed new API access on 31 October 2026, Quora has no API, and Substack's API is read-only, so NexMarket prepares these and a person posts them, then pastes the link back.

## Data

Tables `brand_questions` and `brand_answers` (migration `AddBrandStudio`). Writing help uses the Website AI switch (Website → Setup) and the Groq key.

## Channels (13 Dec 2026)
Grouped as the team runs them. With ads: Instagram, Facebook, WhatsApp Channel, WhatsApp broadcast, YouTube, Google Ads.
Without ads: Snapchat, ShareChat, X (Twitter), LinkedIn, Substack, Reddit, Quora, Practo, Justdial and Google Business Profile.
WhatsApp broadcast, Google Ads and the YouTube script stay in Brand Studio; Snapchat, ShareChat, WhatsApp Channel,
Quora, Reddit, Substack, Practo and Justdial are prepared in Social → Publish for a person to post. Answers started before a channel
existed show it ticked and empty.

## Question Bank rules
A line is kept only if it reads as a question about health or a first visit. Staff lines (greetings, "how can I help"),
one family's own case (an age or a relative), anything holding a hidden name (⟦P1⟧) and chat are left out. English and
Hinglish wordings are compared together, with common spellings and Hindi words read as the same word (pathri = stone).
Each collection first tidies the questions nobody has started: sets aside the ones that no longer count and merges
wordings of one question.
