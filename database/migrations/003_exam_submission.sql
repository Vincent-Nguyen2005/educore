-- Expand-only migration. Apply once to educore_net after 002.
BEGIN;
CREATE TABLE public.exams (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "Title" varchar(200) NOT NULL,
  "OpensAt" timestamptz NOT NULL, "ClosesAt" timestamptz NOT NULL,
  PRIMARY KEY ("TenantId", "Id"), CHECK ("ClosesAt" > "OpensAt")
);
CREATE TABLE public.questions (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "ExamId" uuid NOT NULL,
  "Prompt" varchar(2000) NOT NULL,
  PRIMARY KEY ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "ExamId") REFERENCES public.exams ("TenantId", "Id")
);
CREATE TABLE public.exam_attempts (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "ExamId" uuid NOT NULL, "StudentId" uuid NOT NULL,
  "Status" varchar(32) NOT NULL DEFAULT 'Open',
  PRIMARY KEY ("TenantId", "Id"),
  UNIQUE ("TenantId", "ExamId", "StudentId"),
  FOREIGN KEY ("TenantId", "ExamId") REFERENCES public.exams ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "StudentId") REFERENCES public.students ("TenantId", "Id")
);
ALTER TABLE public.app_users ADD COLUMN "StudentId" uuid NULL;
ALTER TABLE public.app_users ADD CONSTRAINT app_users_student_fk
  FOREIGN KEY ("TenantId", "StudentId") REFERENCES public.students ("TenantId", "Id");
CREATE TABLE public.exam_submissions (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "AttemptId" uuid NOT NULL,
  "StudentId" uuid NOT NULL, "IdempotencyKey" uuid NOT NULL, "AnswersJson" jsonb NOT NULL,
  "Status" varchar(32) NOT NULL DEFAULT 'Pending', "ReceivedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "AttemptId"),
  UNIQUE ("TenantId", "IdempotencyKey"),
  FOREIGN KEY ("TenantId", "AttemptId") REFERENCES public.exam_attempts ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "StudentId") REFERENCES public.students ("TenantId", "Id")
);
CREATE TABLE public.submission_receipts (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "SubmissionId" uuid NOT NULL,
  "Status" varchar(32) NOT NULL DEFAULT 'Accepted', "ReceivedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "SubmissionId"),
  FOREIGN KEY ("TenantId", "SubmissionId") REFERENCES public.exam_submissions ("TenantId", "Id")
);
CREATE TABLE public.submission_outbox (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "ReceiptId" uuid NOT NULL,
  "PublishedAt" timestamptz NULL, "CreatedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "ReceiptId"),
  FOREIGN KEY ("TenantId", "ReceiptId") REFERENCES public.submission_receipts ("TenantId", "Id")
);
CREATE INDEX submission_outbox_pending ON public.submission_outbox ("TenantId", "CreatedAt") WHERE "PublishedAt" IS NULL;
DO $$
DECLARE table_name text;
BEGIN
  FOREACH table_name IN ARRAY ARRAY['exams','questions','exam_attempts','exam_submissions','submission_receipts','submission_outbox'] LOOP
    EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', table_name);
    EXECUTE format('ALTER TABLE public.%I FORCE ROW LEVEL SECURITY', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id())', table_name || '_select', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id())', table_name || '_insert', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id())', table_name || '_update', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id())', table_name || '_delete', table_name);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON public.%I TO educore_app', table_name);
  END LOOP;
END $$;
COMMIT;
