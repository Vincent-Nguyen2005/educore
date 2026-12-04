-- Expand-only autosave state. Apply once after 003.
BEGIN;
ALTER TABLE public.exam_attempts ADD COLUMN "AnswersJson" jsonb NOT NULL DEFAULT '{}'::jsonb;
ALTER TABLE public.exam_attempts ADD COLUMN "AnswerRevision" bigint NOT NULL DEFAULT 0;
ALTER TABLE public.exam_attempts ADD COLUMN "SavedAt" timestamptz NULL;
COMMIT;
