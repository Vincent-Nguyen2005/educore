-- C2: leaner submit_exam. Happy path: 1 membership read, 1 conditional UPDATE that claims the attempt (replaces
-- SELECT ... FOR UPDATE + exam read + UPDATE), 1 answer validation query, 3 INSERTs. The idempotency/duplicate
-- pre-reads are replaced by the unique constraints (ON CONFLICT DO NOTHING) and are only read on the replay path.
-- SECURITY INVOKER: FORCE RLS still applies to every statement. Response contract is unchanged.
BEGIN;
CREATE OR REPLACE FUNCTION public.submit_exam(
  p_tenant uuid, p_attempt uuid, p_student uuid, p_user uuid,
  p_key uuid, p_answers jsonb
) RETURNS jsonb LANGUAGE plpgsql SECURITY INVOKER SET search_path = public AS $$
DECLARE
  v_exam uuid;
  v_submission public.exam_submissions%ROWTYPE;
  v_receipt public.submission_receipts%ROWTYPE;
  v_submission_id uuid := gen_random_uuid();
  v_receipt_id uuid := gen_random_uuid();
  v_answer_count integer;
  v_valid_count integer;
  v_now timestamptz := clock_timestamp();
BEGIN
  IF p_tenant IS DISTINCT FROM public.current_tenant_id() THEN
    RETURN jsonb_build_object('code', 403);
  END IF;
  IF NOT EXISTS (SELECT 1 FROM public.app_users
    WHERE "TenantId" = p_tenant AND "Id" = p_user AND "StudentId" = p_student AND "Active" AND "Role" = 'Student') THEN
    RETURN jsonb_build_object('code', 403);
  END IF;

  -- Claim the attempt: only an Open attempt of this student inside the exam window. The row lock serialises
  -- concurrent submits of the same attempt.
  UPDATE public.exam_attempts a SET "Status" = 'Submitted'
    FROM public.exams e
    WHERE a."TenantId" = p_tenant AND a."Id" = p_attempt AND a."StudentId" = p_student AND a."Status" = 'Open'
      AND e."TenantId" = p_tenant AND e."Id" = a."ExamId" AND v_now >= e."OpensAt" AND v_now <= e."ClosesAt"
    RETURNING a."ExamId" INTO v_exam;

  IF NOT FOUND THEN
    -- Replay of an earlier submit (same key + answers) returns the original receipt; anything else is 404/409.
    SELECT * INTO v_submission FROM public.exam_submissions WHERE "TenantId" = p_tenant AND "AttemptId" = p_attempt;
    IF FOUND THEN
      IF v_submission."StudentId" IS DISTINCT FROM p_student THEN RETURN jsonb_build_object('code', 404); END IF;
      IF v_submission."IdempotencyKey" IS DISTINCT FROM p_key OR v_submission."AnswersJson" IS DISTINCT FROM p_answers THEN
        RETURN jsonb_build_object('code', 409);
      END IF;
      SELECT * INTO v_receipt FROM public.submission_receipts WHERE "TenantId" = p_tenant AND "SubmissionId" = v_submission."Id";
      RETURN jsonb_build_object('code', 202, 'id', v_receipt."Id", 'status', v_receipt."Status", 'receivedAt', v_receipt."ReceivedAt");
    END IF;
    IF EXISTS (SELECT 1 FROM public.exam_attempts WHERE "TenantId" = p_tenant AND "Id" = p_attempt AND "StudentId" = p_student) THEN
      RETURN jsonb_build_object('code', 409);
    END IF;
    RETURN jsonb_build_object('code', 404);
  END IF;

  SELECT count(*), count(q."Id") INTO v_answer_count, v_valid_count
    FROM jsonb_object_keys(p_answers) AS k(value)
    LEFT JOIN public.questions q ON q."TenantId" = p_tenant AND q."ExamId" = v_exam AND q."Id" = k.value::uuid;
  IF v_answer_count = 0 OR v_answer_count <> v_valid_count THEN
    UPDATE public.exam_attempts SET "Status" = 'Open' WHERE "TenantId" = p_tenant AND "Id" = p_attempt;
    RETURN jsonb_build_object('code', 400);
  END IF;

  INSERT INTO public.exam_submissions ("TenantId", "Id", "AttemptId", "StudentId", "IdempotencyKey", "AnswersJson", "ReceivedAt")
    VALUES (p_tenant, v_submission_id, p_attempt, p_student, p_key, p_answers, v_now)
    ON CONFLICT DO NOTHING;
  IF NOT FOUND THEN
    -- The key was already used for another attempt of this tenant.
    UPDATE public.exam_attempts SET "Status" = 'Open' WHERE "TenantId" = p_tenant AND "Id" = p_attempt;
    RETURN jsonb_build_object('code', 409);
  END IF;
  INSERT INTO public.submission_receipts ("TenantId", "Id", "SubmissionId", "ReceivedAt")
    VALUES (p_tenant, v_receipt_id, v_submission_id, v_now);
  INSERT INTO public.submission_outbox ("TenantId", "Id", "ReceiptId", "CreatedAt")
    VALUES (p_tenant, gen_random_uuid(), v_receipt_id, v_now);
  RETURN jsonb_build_object('code', 202, 'id', v_receipt_id, 'status', 'Accepted', 'receivedAt', v_now);
END $$;
REVOKE ALL ON FUNCTION public.submit_exam(uuid,uuid,uuid,uuid,uuid,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.submit_exam(uuid,uuid,uuid,uuid,uuid,jsonb) TO educore_app;
COMMIT;
