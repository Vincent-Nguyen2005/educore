-- Reduce submission transaction round trips while preserving INVOKER RLS and atomic receipt/outbox.
BEGIN;
CREATE FUNCTION public.submit_exam(
  p_tenant uuid, p_attempt uuid, p_student uuid, p_user uuid,
  p_key uuid, p_answers jsonb
) RETURNS jsonb LANGUAGE plpgsql SECURITY INVOKER SET search_path = public AS $$
DECLARE
  v_attempt public.exam_attempts%ROWTYPE;
  v_exam public.exams%ROWTYPE;
  v_submission public.exam_submissions%ROWTYPE;
  v_receipt public.submission_receipts%ROWTYPE;
  v_submission_id uuid;
  v_receipt_id uuid;
  v_answer_count integer;
  v_valid_count integer;
  v_now timestamptz := clock_timestamp();
BEGIN
  IF p_tenant IS DISTINCT FROM public.current_tenant_id() THEN
    RETURN jsonb_build_object('code', 403);
  END IF;

  SELECT * INTO v_attempt FROM public.exam_attempts
    WHERE "TenantId" = p_tenant AND "Id" = p_attempt AND "StudentId" = p_student FOR UPDATE;
  IF NOT FOUND THEN RETURN jsonb_build_object('code', 404); END IF;

  IF NOT EXISTS (SELECT 1 FROM public.app_users
    WHERE "TenantId" = p_tenant AND "Id" = p_user AND "StudentId" = p_student
      AND "Active" AND "Role" = 'Student') THEN
    RETURN jsonb_build_object('code', 403);
  END IF;

  SELECT * INTO v_submission FROM public.exam_submissions
    WHERE "TenantId" = p_tenant AND "AttemptId" = p_attempt;
  IF FOUND THEN
    IF v_submission."IdempotencyKey" IS DISTINCT FROM p_key OR v_submission."AnswersJson" IS DISTINCT FROM p_answers THEN
      RETURN jsonb_build_object('code', 409);
    END IF;
    SELECT * INTO v_receipt FROM public.submission_receipts
      WHERE "TenantId" = p_tenant AND "SubmissionId" = v_submission."Id";
    RETURN jsonb_build_object('code', 202, 'id', v_receipt."Id", 'status', v_receipt."Status", 'receivedAt', v_receipt."ReceivedAt");
  END IF;

  IF EXISTS (SELECT 1 FROM public.exam_submissions WHERE "TenantId" = p_tenant AND "IdempotencyKey" = p_key) THEN
    RETURN jsonb_build_object('code', 409);
  END IF;
  SELECT * INTO v_exam FROM public.exams WHERE "TenantId" = p_tenant AND "Id" = v_attempt."ExamId";
  IF v_attempt."Status" <> 'Open' OR v_now < v_exam."OpensAt" OR v_now > v_exam."ClosesAt" THEN
    RETURN jsonb_build_object('code', 409);
  END IF;

  SELECT count(*) INTO v_answer_count FROM jsonb_object_keys(p_answers);
  SELECT count(*) INTO v_valid_count FROM public.questions q
    WHERE q."TenantId" = p_tenant AND q."ExamId" = v_exam."Id"
      AND q."Id" IN (SELECT answer_key.value::uuid FROM jsonb_object_keys(p_answers) AS answer_key(value));
  IF v_answer_count = 0 OR v_answer_count <> v_valid_count THEN
    RETURN jsonb_build_object('code', 400);
  END IF;

  v_submission_id := gen_random_uuid();
  v_receipt_id := gen_random_uuid();
  INSERT INTO public.exam_submissions ("TenantId", "Id", "AttemptId", "StudentId", "IdempotencyKey", "AnswersJson", "ReceivedAt")
    VALUES (p_tenant, v_submission_id, p_attempt, p_student, p_key, p_answers, v_now);
  INSERT INTO public.submission_receipts ("TenantId", "Id", "SubmissionId", "ReceivedAt")
    VALUES (p_tenant, v_receipt_id, v_submission_id, v_now);
  INSERT INTO public.submission_outbox ("TenantId", "Id", "ReceiptId", "CreatedAt")
    VALUES (p_tenant, gen_random_uuid(), v_receipt_id, v_now);
  UPDATE public.exam_attempts SET "Status" = 'Submitted'
    WHERE "TenantId" = p_tenant AND "Id" = p_attempt;
  RETURN jsonb_build_object('code', 202, 'id', v_receipt_id, 'status', 'Accepted', 'receivedAt', v_now);
END $$;
REVOKE ALL ON FUNCTION public.submit_exam(uuid,uuid,uuid,uuid,uuid,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.submit_exam(uuid,uuid,uuid,uuid,uuid,jsonb) TO educore_app;
COMMIT;
