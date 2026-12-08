-- C2: submit_exam validates answer keys against questions of one exam; without this index PostgreSQL scans every
-- question of the tenant (Index Cond on TenantId only, Filter on ExamId).
CREATE INDEX IF NOT EXISTS questions_tenant_exam ON public.questions ("TenantId", "ExamId");
