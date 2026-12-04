-- Invoke with: psql -v attempt_id=<UUID> -f /tests/qa02-offline-check.sql
SELECT a."AnswerRevision", a."AnswersJson"::text, a."Status",
       count(DISTINCT s."Id") AS submissions,
       count(DISTINCT r."Id") AS receipts
FROM public.exam_attempts a
LEFT JOIN public.exam_submissions s
  ON s."TenantId" = a."TenantId" AND s."AttemptId" = a."Id"
LEFT JOIN public.submission_receipts r
  ON r."TenantId" = s."TenantId" AND r."SubmissionId" = s."Id"
WHERE a."Id" = :'attempt_id'::uuid
GROUP BY a."AnswerRevision", a."AnswersJson", a."Status";
