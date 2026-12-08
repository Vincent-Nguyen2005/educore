-- C2: EXPLAIN ANALYZE of each statement in submit_exam under educore_app (FORCE RLS active). Rolled back.
BEGIN;
SET LOCAL ROLE educore_app;
SELECT set_config('app.tenant_id', '11111111-1111-4111-8111-111111111111', true);
CREATE TEMP TABLE ids ON COMMIT DROP AS SELECT gen_random_uuid() exam, gen_random_uuid() q, gen_random_uuid() st, gen_random_uuid() att, gen_random_uuid() usr, gen_random_uuid() k;
INSERT INTO exams SELECT '11111111-1111-4111-8111-111111111111', exam, 'explain', now()-interval '1 minute', now()+interval '1 hour' FROM ids;
INSERT INTO questions SELECT '11111111-1111-4111-8111-111111111111', q, exam, 'q' FROM ids;
INSERT INTO students ("TenantId","Id","StudentNumber","FullName") SELECT '11111111-1111-4111-8111-111111111111', st, 'explain-'||st, 'x' FROM ids;
INSERT INTO exam_attempts ("TenantId","Id","ExamId","StudentId") SELECT '11111111-1111-4111-8111-111111111111', att, exam, st FROM ids;
INSERT INTO app_users ("TenantId","Id","Email","PasswordHash","Role","StudentId") SELECT '11111111-1111-4111-8111-111111111111', usr, 'explain-'||usr||'@x', 'x', 'Student', st FROM ids;
\set t '\'11111111-1111-4111-8111-111111111111\''
SELECT att AS att, st AS st, usr AS usr, exam AS exam, q AS q, k AS k FROM ids \gset
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF) SELECT * FROM exam_attempts WHERE "TenantId" = :t AND "Id" = :'att' AND "StudentId" = :'st' FOR UPDATE;
EXPLAIN (ANALYZE, COSTS OFF) SELECT 1 FROM app_users WHERE "TenantId" = :t AND "Id" = :'usr' AND "StudentId" = :'st' AND "Active" AND "Role" = 'Student';
EXPLAIN (ANALYZE, COSTS OFF) SELECT * FROM exam_submissions WHERE "TenantId" = :t AND "AttemptId" = :'att';
EXPLAIN (ANALYZE, COSTS OFF) SELECT 1 FROM exam_submissions WHERE "TenantId" = :t AND "IdempotencyKey" = :'k';
EXPLAIN (ANALYZE, COSTS OFF) SELECT count(*) FROM questions q WHERE q."TenantId" = :t AND q."ExamId" = :'exam' AND q."Id" IN (SELECT value::uuid FROM jsonb_object_keys(jsonb_build_object(:'q', '4')) AS k(value));
EXPLAIN (ANALYZE, COSTS OFF) SELECT public.submit_exam(:t, :'att', :'st', :'usr', :'k', jsonb_build_object(:'q', '4'));
ROLLBACK;
