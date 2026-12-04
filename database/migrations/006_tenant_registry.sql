-- Control-plane registry: application role can read active tenants, only bootstrap role can provision.
BEGIN;
CREATE TABLE public.tenant_registry (
  "Id" uuid PRIMARY KEY, "Slug" varchar(63) NOT NULL UNIQUE,
  "State" varchar(16) NOT NULL CHECK ("State" IN ('Pending','Active','Disabled')),
  "CreatedAt" timestamptz NOT NULL DEFAULT now(), "ActivatedAt" timestamptz NULL
);
CREATE TABLE public.tenant_provision_audit (
  "Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL REFERENCES public.tenant_registry ("Id"),
  "Action" varchar(64) NOT NULL, "At" timestamptz NOT NULL DEFAULT now()
);
INSERT INTO public.tenant_registry ("Id","Slug","State","ActivatedAt") VALUES
  ('11111111-1111-4111-8111-111111111111','a','Active',now()),
  ('22222222-2222-4222-8222-222222222222','b','Active',now());
REVOKE ALL ON public.tenant_registry, public.tenant_provision_audit FROM PUBLIC;
GRANT SELECT ON public.tenant_registry TO educore_app;
COMMIT;
