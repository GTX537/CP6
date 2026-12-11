-- 只处理 DatabaseInit 在新私有库生成的唯一内建账号。
-- 保留审批等种子引用所需的用户 ID 和管理员角色。空哈希无法通过 BCrypt 校验。
BEGIN;
DO $redact$
BEGIN
    IF (SELECT count(*) FROM public."Sys_Users") <> 1 THEN
        RAISE EXCEPTION 'PG 基准库只允许一条首管理员种子记录';
    END IF;

    UPDATE public."Sys_Users"
    SET "Password" = '', "MustChangePassword" = true
    WHERE "UserName" = 'admin' AND "IsPlatformAdmin" AND "Enable"
      AND "ExternalProvider" IS NULL AND "ExternalSubject" IS NULL
      AND "Email" IS NULL AND "QuickPinHash" IS NULL
      AND NOT "TwoFactorEnabled" AND "TwoFactorSecret" IS NULL
      AND NOT "AllowPasswordFallback";

    IF NOT FOUND THEN
        RAISE EXCEPTION 'PG 基准库未找到预期的本地首管理员';
    END IF;
END;
$redact$;
COMMIT;
