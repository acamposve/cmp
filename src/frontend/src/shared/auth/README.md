# shared/auth — Seguridad de sesión (Doc 16 §4)

- Access Token (5-15 min): SOLO en memoria. Prohibido localStorage/sessionStorage.
- Refresh Token: cookie HttpOnly; Secure; SameSite=Strict con protección CSRF.
- Contexto de empresa: company_id del JWT contextual; nunca del frontend.
