UPDATE product_profiles
SET status = 3,
    published = true,
    published_at = COALESCE(published_at, created_at),
    checksum = COALESCE(checksum, repeat('0', 64))
WHERE id IN (SELECT DISTINCT product_profile_id FROM devices)
  AND status IN (1, 2);

ALTER TABLE product_profiles
    ADD CONSTRAINT ck_product_profiles_publication CHECK (
        (status IN (1, 2) AND published = false AND checksum IS NULL AND published_at IS NULL)
        OR (status IN (3, 4) AND published = true AND checksum IS NOT NULL AND published_at IS NOT NULL));

CREATE FUNCTION protect_published_profile_version()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status IN (3, 4) THEN
            RAISE EXCEPTION 'published profile versions are immutable'
                USING ERRCODE = '55000', CONSTRAINT = 'ck_product_profiles_immutable';
        END IF;
        RETURN OLD;
    END IF;

    IF OLD.status IN (3, 4) AND (
        NEW.profile_key IS DISTINCT FROM OLD.profile_key
        OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
        OR NEW.name IS DISTINCT FROM OLD.name
        OR NEW.manufacturer IS DISTINCT FROM OLD.manufacturer
        OR NEW.model IS DISTINCT FROM OLD.model
        OR NEW.version IS DISTINCT FROM OLD.version
        OR NEW.driver_id IS DISTINCT FROM OLD.driver_id
        OR NEW.driver_version_range IS DISTINCT FROM OLD.driver_version_range
        OR NEW.transport_config_schema IS DISTINCT FROM OLD.transport_config_schema
        OR NEW.device_config_schema IS DISTINCT FROM OLD.device_config_schema
        OR NEW.properties_json IS DISTINCT FROM OLD.properties_json
        OR NEW.functions_json IS DISTINCT FROM OLD.functions_json
        OR NEW.events_json IS DISTINCT FROM OLD.events_json
        OR NEW.widget_hints IS DISTINCT FROM OLD.widget_hints
        OR NEW.platform_contract_range IS DISTINCT FROM OLD.platform_contract_range
        OR NEW.checksum IS DISTINCT FROM OLD.checksum
        OR NEW.published_at IS DISTINCT FROM OLD.published_at
        OR NEW.created_at IS DISTINCT FROM OLD.created_at
        OR (OLD.status = 4 AND NEW.status <> 4)
        OR (OLD.status = 3 AND NEW.status NOT IN (3, 4))) THEN
        RAISE EXCEPTION 'published profile versions are immutable'
            USING ERRCODE = '55000', CONSTRAINT = 'ck_product_profiles_immutable';
    END IF;

    RETURN NEW;
END;
$$;

CREATE TRIGGER product_profiles_immutable
BEFORE UPDATE OR DELETE ON product_profiles
FOR EACH ROW
EXECUTE FUNCTION protect_published_profile_version();

CREATE FUNCTION ensure_device_profile_published()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM product_profiles profile
        WHERE profile.tenant_id = NEW.tenant_id
          AND profile.id = NEW.product_profile_id
          AND profile.status = 3) THEN
        RAISE EXCEPTION 'device profile must be published and active'
            USING ERRCODE = '23514', CONSTRAINT = 'ck_devices_profile_published';
    END IF;

    RETURN NEW;
END;
$$;

CREATE TRIGGER devices_require_published_profile
BEFORE INSERT OR UPDATE OF product_profile_id ON devices
FOR EACH ROW
EXECUTE FUNCTION ensure_device_profile_published();
