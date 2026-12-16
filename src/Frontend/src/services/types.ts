/**
 * TypeScript mirrors of the backend DTOs (KanbanBoard.Api/Models/Dtos.cs).
 * Enum values travel as their string names.
 */

export const WORK_ITEM_TYPES = ['Bug', 'Feature', 'UserStory', 'Epic', 'Task'] as const;
export type WorkItemType = (typeof WORK_ITEM_TYPES)[number];

export const WORK_ITEM_STATES = ['New', 'Active', 'Resolved', 'Closed', 'Removed'] as const;
export type WorkItemState = (typeof WORK_ITEM_STATES)[number];

/** States that have a board column (Removed items are hidden from the board). */
export const BOARD_STATES: readonly WorkItemState[] = ['New', 'Active', 'Resolved', 'Closed'];

/**
 * How each state is named on the board (1.19.0). The API keeps the state names;
 * "New" is shown as "To Do" because it holds both new reports and cards sent
 * back after a failed retest.
 */
export const STATE_LABELS: Record<WorkItemState, string> = {
  New: 'To Do',
  Active: 'Active',
  Resolved: 'Resolved',
  Closed: 'Closed',
  Removed: 'Removed',
};

/** Retest results a person records on the board (1.19.0). */
export const TEST_RESULTS = ['Passed', 'Failed'] as const;
export type TestResult = (typeof TEST_RESULTS)[number];

/** Where a card goes when a retest result is saved: Passed closes it, Failed sends it back to To Do. */
export const TEST_RESULT_STATE: Record<TestResult, WorkItemState> = { Passed: 'Closed', Failed: 'New' };

/** The board's name for a state; unknown values are shown as they are. */
export function stateLabel(state: string): string {
  return (STATE_LABELS as Record<string, string>)[state] ?? state;
}

export const SEVERITIES = ['1 - Critical', '2 - High', '3 - Medium', '4 - Low'] as const;

export const PRIORITY_LABELS: Readonly<Record<number, string>> = {
  1: 'Critical',
  2: 'High',
  3: 'Medium',
  4: 'Low',
};

/** Human-friendly labels for type names. */
export const TYPE_LABELS: Readonly<Record<WorkItemType, string>> = {
  Bug: 'Bug',
  Feature: 'Feature',
  UserStory: 'User Story',
  Epic: 'Epic',
  Task: 'Task',
};

/**
 * Who a card's discussion is waiting for (1.9.0): AwaitingAgent = a human
 * commented and no AI has replied; UnreadReply = an AI replied and nobody has
 * opened the card since.
 */
export type DiscussionStatus = 'AwaitingAgent' | 'UnreadReply';

export interface FieldChange {
  old: string | null;
  new: string | null;
}

export interface WorkItemHistoryEntry {
  id: number;
  workItemId: number;
  changeDate: string;
  author: string;
  isAiAction: boolean;
  agentName: string | null;
  changedFields: Record<string, FieldChange>;
  comment: string | null;
  /** When the author last edited the comment (1.13.0); null/absent if never. */
  editedAt?: string | null;
}

export interface WorkItem {
  id: number;
  title: string;
  description: string | null;
  type: WorkItemType;
  state: WorkItemState;
  priority: number;
  /** Position in its column's work order, 1 = do first (1.22.0). */
  rank?: number | null;
  severity: string;
  assignedTo: string | null;
  areaPath: string;
  iterationPath: string;
  /** The product the card belongs to (1.30.0), e.g. "ReadOut". Always sent by the server. */
  product?: string;
  /** Program name (1.4.0), or null. */
  program: string | null;
  /** Version of the program a bug was found in (1.7.0), or null. */
  programVersion: string | null;
  /** Version the bug was fixed in (1.17.0), or null. */
  fixedInVersion?: string | null;
  /** A person's latest retest (1.19.0). */
  testResult?: TestResult | null;
  /** The version that retest was done on. */
  testedInVersion?: string | null;
  /** Tags, sorted (1.4.0). */
  tags: string[];
  aiModified: boolean;
  aiAgentIdentity: string | null;
  /** When a human last commented (1.8.0; used by agents), or null. */
  lastHumanCommentAt?: string | null;
  lastHumanCommentBy?: string | null;
  /** When an AI agent last commented (1.9.0), or null. */
  lastAgentCommentAt?: string | null;
  lastAgentCommentBy?: string | null;
  /** Comments in the card's history (1.9.0). */
  commentCount?: number;
  discussionStatus?: DiscussionStatus | null;
  /** Client-only (1.10.0): this browser has not read the newest comment. */
  unread?: boolean;
  lastModifiedBy: string;
  /** Who created it (1.16.0); "Name (in-app report)" / "In-app report" for in-app reports. */
  createdBy?: string;
  createdAt: string;
  updatedAt: string;
  history?: WorkItemHistoryEntry[] | null;
  /** Files attached (1.14.0). */
  fileCount?: number;
  /** Attached files, oldest first (single-item requests only). */
  files?: WorkItemFile[] | null;
}

/** A log or other file attached to a work item (1.14.0). */
export interface WorkItemFile {
  id: number;
  workItemId: number;
  fileName: string;
  /** text/plain, application/zip, application/gzip or application/x-7z-compressed. */
  contentType: string;
  length: number;
  addedBy: string;
  isAiAction: boolean;
  addedAt: string;
}

export interface BoardColumn {
  id: number;
  name: string;
  state: WorkItemState;
  wipLimit: number | null;
  itemCount: number;
  isOverWipLimit: boolean;
  items: WorkItem[];
}

export interface Swimlane {
  id: number;
  name: string;
  sortOrder: number;
  isDefault: boolean;
}

export interface BoardMetadata {
  types: string[];
  states: string[];
  severities: string[];
  priorities: Record<string, string>;
  assignees: string[];
  programs: string[];
  tags: string[];
  /** Counts for the Discussion filter (1.9.0): the shown product's (1.30.0). */
  awaitingAgentCount?: number;
  unreadReplyCount?: number;
  /** Every product with its own counts, in the switcher's order (1.30.0). */
  products?: ProductSummary[];
  /** The product the board was filtered to, or null for all (1.30.0). */
  product?: string | null;
}

/** A product the board is split into (1.30.0): GET api/ui/products. */
export interface Product {
  id: number;
  name: string;
  sortOrder: number;
  /** Its programs; their names also work as the product. */
  programs: string[];
}

/** A product with its counts on the board (1.30.0). */
export interface ProductSummary {
  id: number;
  name: string;
  itemCount: number;
  awaitingAgentCount: number;
  unreadReplyCount: number;
}

export interface Board {
  name: string;
  columns: BoardColumn[];
  swimlanes: Swimlane[];
  removedCount: number;
  metadata: BoardMetadata;
}

/** Quick-filter toolbar state (spec 5.1). Empty/undefined means "no filter". */
export interface BoardFilter {
  /** The product whose board is shown (1.30.0). */
  product?: string;
  type?: WorkItemType | '';
  state?: WorkItemState | '';
  aiModified?: boolean;
  program?: string;
  tag?: string;
  /** Only cards without this tag (1.28.0). */
  withoutTag?: string;
  discussion?: DiscussionStatus;
  /** Client-only (1.10.0): show only cards with comments this browser hasn't read. */
  unreadOnly?: boolean;
}

export interface CreateWorkItemRequest {
  title: string;
  type: WorkItemType;
  description?: string | null;
  state?: WorkItemState;
  priority?: number;
  severity?: string;
  assignedTo?: string | null;
  areaPath?: string;
  iterationPath?: string;
  /** The product it is for (1.30.0); the server defaults to ProveOut/CallOut. */
  product?: string;
  program?: string | null;
  programVersion?: string;
  fixedInVersion?: string;
  tags?: string[];
  comment?: string;
}

export type UpdateWorkItemRequest = Partial<{
  title: string;
  description: string;
  type: WorkItemType;
  state: WorkItemState;
  priority: number;
  severity: string;
  assignedTo: string;
  areaPath: string;
  iterationPath: string;
  /** Moves the card to another product (1.30.0). */
  product: string;
  /** '' removes the program. */
  program: string;
  /** '' clears it. */
  programVersion: string;
  fixedInVersion: string;
  /** "Passed" | "Failed"; '' clears it. */
  testResult: string;
  testedInVersion: string;
  /** Replaces all tags. */
  tags: string[];
  comment: string;
}>;

/** Drop a card between two others (1.22.0): body of PUT workitems/{id}/position. */
export interface PositionWorkItemRequest {
  state: WorkItemState;
  afterId: number | null;
  beforeId: number | null;
}

/** An uploaded image (POST api/ui/attachments). */
export interface AttachmentInfo {
  id?: string;
  fileName: string;
  contentType?: string;
  length?: number;
  /** Relative URL, e.g. api/ui/attachments/{id}. */
  url: string;
  markdown?: string;
}

/** RFC 7807 problem body returned by the API on errors. */
export interface ProblemDetails {
  title?: string;
  detail?: string;
  status?: number;
  errors?: Record<string, string[]>;
}

/** Settings screen lock (1.29.0): GET api/ui/admin/status. */
export interface AdminStatus {
  /** An admin password is set on the server (sudo qatrack-admin set-admin-password). */
  passwordSet: boolean;
  /** This browser has unlocked Settings. */
  unlocked: boolean;
}

/** One attempt to deliver an event to the webhook (1.29.0). */
export interface WebhookDelivery {
  id: number;
  /** null for "Send test". */
  eventId: number | null;
  /** e.g. workitem.created, webhook.test, or "skipped". */
  eventType: string;
  workItemId: number | null;
  attemptedAt: string;
  attempt: number;
  statusCode: number | null;
  error: string | null;
  durationMs: number;
  succeeded: boolean;
}

/** The webhook as Settings shows it; the secret itself is never sent back. */
export interface WebhookSettings {
  url: string | null;
  enabled: boolean;
  secretSet: boolean;
  secretCreatedAt: string | null;
  updatedAt: string | null;
  /** Events recorded but not sent yet. */
  pending: number;
  /** Newest first. */
  deliveries: WebhookDelivery[];
}

/** A new signing secret: returned once, never again. */
export interface WebhookSecret {
  secret: string;
  createdAt: string;
}
