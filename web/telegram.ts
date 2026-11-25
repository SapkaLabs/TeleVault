import { z } from "zod/mini";
import { accountId, auth, request, type BrowserGrant } from "./protocol";

const delivery = z.enum(["telegram", "sms", "call"]);
const problem = z.union([
  z.object({ kind: z.enum([
    "invalid_code", "code_expired", "wrong_password", "unsupported_challenge",
    "service_unavailable", "outcome_unknown", "fresh_login_required", "identity_mismatch", "revocation_unconfirmed",
  ]) }),
  z.object({ kind: z.literal("wait"), retry_at: z.int() }),
]);
const prompt = z.object({
  delivery,
  digits: z.int(),
  next_delivery: z.nullable(delivery),
  resend_at: z.nullable(z.int()),
});
const phase = z.union([
  z.object({ kind: z.literal("disconnected") }),
  z.object({ kind: z.literal("requesting") }),
  z.object({ kind: z.literal("checking") }),
  z.object({ kind: z.literal("connected"), paused: z.boolean() }),
  z.object({ kind: z.literal("code"), prompt, problem: z.nullable(problem) }),
  z.object({ kind: z.literal("password"), problem: z.nullable(problem) }),
  z.object({ kind: z.literal("interrupted"), problem }),
  z.object({ kind: z.literal("revoking"), problem: z.nullable(problem) }),
]);
const account = z.object({
  id: accountId, name: z.string(), attempt: z.nullable(z.string()), phase,
  archive_erasure: z.optional(z.object({ revision: z.int(), cleanup_pending: z.boolean() })),
  capture: z.optional(z.object({
    connection: z.enum(["connecting", "receiving", "interrupted"]),
    known_gap: z.boolean(),
  })),
});
const setup = z.object({
  registered: z.boolean(),
  registration_unavailable: z.boolean(),
  accounts: z.array(account),
});

export type Setup = z.infer<typeof setup>;
export type TelegramAccount = z.infer<typeof account>;
export type TelegramProblem = z.infer<typeof problem>;
export type Delivery = z.infer<typeof delivery>;

export type LoginAction =
  | { kind: "code"; code: string }
  | { kind: "password"; password: string }
  | { kind: "resend" | "retry_send" | "cancel" };

export type Control = "pause" | "resume" | "disconnect" | "retry_revocation" | "retry_verification";

const path = "/api/v1/telegram";

export async function loadSetup(grant: BrowserGrant, signal: AbortSignal) {
  const response = await request(`${path}/setup`, { headers: auth(grant), signal });
  return setup.parse(await response.json());
}

async function command(grant: BrowserGrant, endpoint: string, data: unknown, method = "POST") {
  await request(path + endpoint, {
    method,
    headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify(data),
  });
}

export function saveRegistration(grant: BrowserGrant, apiId: number, apiHash: string) {
  return command(grant, "/setup", { api_id: apiId, api_hash: apiHash }, "PUT");
}

export function addAccount(grant: BrowserGrant, name: string) {
  return command(grant, "/accounts", { name });
}

export function beginLogin(grant: BrowserGrant, account: TelegramAccount, phone: string) {
  return command(grant, `/accounts/${account.id}/login-attempts`, { phone });
}

export function advanceLogin(grant: BrowserGrant, account: TelegramAccount, attempt: string, action: LoginAction) {
  return command(grant, `/accounts/${account.id}/login-attempts/${encodeURIComponent(attempt)}`, action);
}

export function controlAccount(grant: BrowserGrant, account: TelegramAccount, action: Control) {
  return command(grant, `/accounts/${account.id}/control`, action);
}

export async function eraseArchive(grant: BrowserGrant, account: TelegramAccount["id"], revision: number, confirmation: string) {
  const response = await request(`${path}/accounts/${account}/archive-erasure`, {
    method: "POST", headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ revision, confirmation }),
  });
  return z.object({ state: z.enum(["complete", "cleanup_pending"]) }).parse(await response.json()).state;
}
