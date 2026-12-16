/**
 * Thin, typed client for the browser endpoints under `api/ui`.
 *
 * Security notes:
 * - Every request sends `X-Requested-With: QATrack`; the server rejects
 *   mutations without it (CSRF defence, see UiRequestGuardMiddleware).
 * - URLs are relative (`api/ui/...`, no leading slash) so the SPA keeps
 *   working when IIS hosts it under a virtual directory.
 * - The optional display name is percent-encoded because HTTP header values
 *   must be ISO-8859-1; the server decodes it.
 */
import type {
  AdminStatus,
  AttachmentInfo,
  Board,
  BoardFilter,
  CreateWorkItemRequest,
  ProblemDetails,
  PositionWorkItemRequest,
  Product,
  UpdateWorkItemRequest,
  WorkItem,
  WorkItemFile,
  WorkItemHistoryEntry,
  WebhookDelivery,
  WebhookSecret,
  WebhookSettings,
} from './types';
import type { SearchResults } from './search';

export const UI_API_BASE = 'api/ui/';
export const AUTH_API_BASE = 'api/auth/';

/** Response of GET api/auth/status. */
export interface AuthStatus {
  required: boolean;
  authenticated: boolean;
}
export const REQUESTED_WITH_HEADER = 'X-Requested-With';
export const REQUESTED_WITH_VALUE = 'QATrack';
export const DISPLAY_NAME_HEADER = 'X-User-Display-Name';
/** Title of the 401 sent when the board's own sign-in is missing (AccessControlMiddleware). */
export const BOARD_SIGN_IN_REQUIRED = 'Sign-in required';

/** Error thrown for non-2xx responses, carrying the parsed problem details. */
export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly problem: ProblemDetails,
  ) {
    super(describeProblem(status, problem));
    this.name = 'ApiError';
  }
}

/** Builds a readable one-line message from a problem response. */
export function describeProblem(status: number, problem: ProblemDetails): string {
  const fieldErrors = problem.errors
    ? Object.entries(problem.errors).flatMap(([field, messages]) =>
        messages.map((m) => (field && !m.includes(field) ? `${field}: ${m}` : m)),
      )
    : [];
  if (fieldErrors.length > 0) {
    return fieldErrors.join(' ');
  }
  return problem.detail ?? problem.title ?? `Request failed with status ${status}.`;
}

/**
 * Serializes board filters into a query string. Empty values are omitted so
 * the server treats them as "no filter". Returns '' or '?a=b&c=d'.
 */
export function buildQuery(filter: BoardFilter): string {
  const params = new URLSearchParams();
  if (filter.product) params.set('product', filter.product);
  if (filter.type) params.set('type', filter.type);
  if (filter.state) params.set('state', filter.state);
  if (filter.aiModified) params.set('aiModified', 'true');
  if (filter.program) params.set('program', filter.program);
  if (filter.tag) params.set('tag', filter.tag);
  if (filter.withoutTag) params.set('withoutTag', filter.withoutTag);
  if (filter.discussion) params.set('discussion', filter.discussion);
  const qs = params.toString();
  return qs ? `?${qs}` : '';
}

export interface ApiClientOptions {
  /** Base URL for the UI API; defaults to the relative `api/ui/`. */
  baseUrl?: string;
  /** Injectable fetch for tests. */
  fetchImpl?: typeof fetch;
  /** Returns the user's self-reported name (or null) for audit attribution. */
  getDisplayName?: () => string | null;
  /**
   * Called when board data is refused with 401 (no or expired sign-in, or
   * the shared password was changed). The app shows its sign-in dialog.
   */
  onUnauthorized?: () => void;
  /** Base URL for the sign-in endpoints; defaults to the relative `api/auth/`. */
  authBaseUrl?: string;
}

export class ApiClient {
  private readonly baseUrl: string;
  private readonly fetchImpl: typeof fetch;
  private readonly getDisplayName: () => string | null;
  private readonly onUnauthorized: () => void;
  private readonly authBaseUrl: string;

  constructor(options: ApiClientOptions = {}) {
    this.baseUrl = options.baseUrl ?? UI_API_BASE;
    // Bind so window.fetch keeps its required `this`.
    this.fetchImpl = options.fetchImpl ?? window.fetch.bind(window);
    this.getDisplayName = options.getDisplayName ?? (() => null);
    this.onUnauthorized = options.onUnauthorized ?? (() => undefined);
    this.authBaseUrl = options.authBaseUrl ?? AUTH_API_BASE;
  }

  /**
   * GET the board (columns, WIP status, filtered cards). With `timeoutMs`, a
   * request still unanswered (or still downloading) after that long is
   * abandoned with an ApiError, so a stalled connection can't hang the board.
   */
  getBoard(filter: BoardFilter = {}, options: { timeoutMs?: number } = {}): Promise<Board> {
    return this.send<Board>('GET', this.baseUrl + `board${buildQuery(filter)}`, undefined, true, options.timeoutMs);
  }

  /** Searches titles, descriptions and comments (1.26.0), within one product when given (1.30.0). */
  search(query: string, product?: string | null): Promise<SearchResults> {
    const scope = product ? `&product=${encodeURIComponent(product)}` : '';
    return this.request<SearchResults>('GET', `search?q=${encodeURIComponent(query)}${scope}`);
  }

  /** The products the board is split into, in the switcher's order (1.30.0). */
  getProducts(): Promise<Product[]> {
    return this.send<Product[]>('GET', this.baseUrl + 'products', undefined, true);
  }

  /** GET one work item with full history. */
  getWorkItem(id: number): Promise<WorkItem> {
    return this.request<WorkItem>('GET', `workitems/${encodeURIComponent(String(id))}`);
  }

  createWorkItem(body: CreateWorkItemRequest): Promise<WorkItem> {
    return this.request<WorkItem>('POST', 'workitems', body);
  }

  updateWorkItem(id: number, body: UpdateWorkItemRequest): Promise<WorkItem> {
    return this.request<WorkItem>('PATCH', `workitems/${encodeURIComponent(String(id))}`, body);
  }

  /** Puts a card at a spot in a column; its priority follows its neighbours (1.22.0). */
  positionWorkItem(id: number, body: PositionWorkItemRequest): Promise<WorkItem> {
    return this.request<WorkItem>('PUT', `workitems/${encodeURIComponent(String(id))}/position`, body);
  }

  addComment(id: number, text: string): Promise<WorkItemHistoryEntry> {
    return this.request<WorkItemHistoryEntry>('POST', `workitems/${encodeURIComponent(String(id))}/comments`, { text });
  }

  /** Replaces the text of a comment you wrote (1.13.0). */
  editComment(id: number, commentId: number, text: string): Promise<WorkItemHistoryEntry> {
    return this.request<WorkItemHistoryEntry>(
      'PUT', `workitems/${encodeURIComponent(String(id))}/comments/${encodeURIComponent(String(commentId))}`, { text });
  }

  /** Deletes a comment you wrote, completely (1.27.0). */
  async deleteComment(id: number, commentId: number): Promise<void> {
    await this.request<void>(
      'DELETE', `workitems/${encodeURIComponent(String(id))}/comments/${encodeURIComponent(String(commentId))}`);
  }

  /** Records that the card was opened, clearing an unread AI reply (not an edit). */
  async markRead(id: number): Promise<void> {
    await this.request<void>('POST', `workitems/${encodeURIComponent(String(id))}/read`);
  }


  /** Uploads an image for a description or comment. */
  uploadAttachment(file: File): Promise<AttachmentInfo> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.request<AttachmentInfo>('POST', 'attachments', form);
  }

  /** Attaches a log or other file to a card (1.14.0). */
  attachFile(id: number, file: File): Promise<WorkItemFile> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.request<WorkItemFile>('POST', `workitems/${encodeURIComponent(String(id))}/files`, form);
  }

  /** Removes a file from a card (the server keeps it for the audit trail). */
  async removeFile(id: number, fileId: number): Promise<void> {
    await this.request<void>('DELETE', `workitems/${encodeURIComponent(String(id))}/files/${encodeURIComponent(String(fileId))}`);
  }

  /** Link that shows a text file in the browser, or downloads it with download=true. */
  fileUrl(id: number, fileId: number, download = false): string {
    return `${this.baseUrl}workitems/${encodeURIComponent(String(id))}/files/${encodeURIComponent(String(fileId))}${download ? '?download=true' : ''}`;
  }

  /** Whether a shared password is configured and whether this browser is signed in. */
  getAuthStatus(): Promise<AuthStatus> {
    return this.send<AuthStatus>('GET', this.authBaseUrl + 'status');
  }

  /** Signs in with the shared password (throws ApiError 401 / 429 on failure). */
  async login(password: string): Promise<void> {
    await this.send<void>('POST', this.authBaseUrl + 'login', { password });
  }

  /** Ends this browser's session. */
  async logout(): Promise<void> {
    await this.send<void>('POST', this.authBaseUrl + 'logout');
  }

  // ---- Settings (1.29.0): unlocked with the admin password ----

  /** Whether an admin password is set on the server and this browser has unlocked Settings. */
  getAdminStatus(): Promise<AdminStatus> {
    return this.admin<AdminStatus>('GET', 'status');
  }

  /** Unlocks Settings (throws ApiError 401 for a wrong password, 403 when none is set). */
  async unlockAdmin(password: string): Promise<void> {
    await this.admin<void>('POST', 'unlock', { password });
  }

  /** Locks Settings again in this browser. */
  async lockAdmin(): Promise<void> {
    await this.admin<void>('POST', 'lock');
  }

  getWebhook(): Promise<WebhookSettings> {
    return this.admin<WebhookSettings>('GET', 'webhook');
  }

  updateWebhook(body: { url: string | null; enabled: boolean }): Promise<WebhookSettings> {
    return this.admin<WebhookSettings>('PUT', 'webhook', body);
  }

  /** Makes a new signing secret; the only time it is ever returned. */
  newWebhookSecret(): Promise<WebhookSecret> {
    return this.admin<WebhookSecret>('POST', 'webhook/secret');
  }

  /** Sends a webhook.test event now and returns how it went. */
  sendWebhookTest(): Promise<WebhookDelivery> {
    return this.admin<WebhookDelivery>('POST', 'webhook/test');
  }

  /**
   * Settings requests. A 401 there usually means "Settings locked" (the
   * caller asks for the admin password), so only a lost BOARD sign-in
   * ("Sign-in required") opens the board's sign-in dialog.
   */
  private async admin<T>(method: string, path: string, body?: unknown): Promise<T> {
    try {
      return await this.send<T>(method, `${this.baseUrl}admin/${path}`, body);
    } catch (err) {
      if (err instanceof ApiError && err.status === 401 && err.problem.title === BOARD_SIGN_IN_REQUIRED) {
        this.onUnauthorized();
      }
      throw err;
    }
  }

  private request<T>(method: string, path: string, body?: unknown): Promise<T> {
    return this.send<T>(method, this.baseUrl + path, body, true);
  }

  private async send<T>(method: string, url: string, body?: unknown, isBoardData = false, timeoutMs?: number): Promise<T> {
    const abort = timeoutMs ? new AbortController() : null;
    const timer = abort ? setTimeout(() => abort.abort(), timeoutMs) : undefined;
    try {
      return await this.sendOnce<T>(method, url, body, isBoardData, abort?.signal);
    } catch (err) {
      if (abort?.signal.aborted) {
        throw new ApiError(0, { title: 'Timed out', detail: 'The QATrack server is taking too long to answer. The board will try again by itself.' });
      }
      throw err;
    } finally {
      clearTimeout(timer);
    }
  }

  private async sendOnce<T>(method: string, url: string, body: unknown, isBoardData: boolean, signal?: AbortSignal): Promise<T> {
    const headers: Record<string, string> = {
      Accept: 'application/json',
      [REQUESTED_WITH_HEADER]: REQUESTED_WITH_VALUE,
    };
    const name = this.getDisplayName()?.trim();
    if (name) {
      headers[DISPLAY_NAME_HEADER] = encodeURIComponent(name);
    }
    // FormData sets its own multipart Content-Type (with the boundary).
    const isForm = typeof FormData !== 'undefined' && body instanceof FormData;
    if (body !== undefined && !isForm) {
      headers['Content-Type'] = 'application/json';
    }

    let response: Response;
    try {
      response = await this.fetchImpl(url, {
        method,
        headers,
        body: body === undefined ? undefined : isForm ? (body as FormData) : JSON.stringify(body),
        credentials: 'same-origin',
        cache: 'no-store',
        signal,
      });
    } catch {
      throw new ApiError(0, { title: 'Network error', detail: 'Could not reach the QATrack server. Check your connection and try again.' });
    }

    if (!response.ok) {
      let problem: ProblemDetails = {};
      try {
        problem = (await response.json()) as ProblemDetails;
      } catch {
        // Non-JSON error body (e.g. IIS error page) - fall back to the status.
      }
      if (response.status === 401 && isBoardData) this.onUnauthorized();
      throw new ApiError(response.status, problem);
    }

    if (response.status === 204) {
      return undefined as T;
    }
    return (await response.json()) as T;
  }
}
