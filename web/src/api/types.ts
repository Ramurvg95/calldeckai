// Shapes returned by the dashboard API (docs/api.md). Enum values are lowercase snake_case strings.

export type Urgency = 'urgent' | 'soon' | 'routine'

export type Outcome = 'safety_escalated' | 'booked' | 'order_placed' | 'lead_captured' | 'info_only' | 'abandoned'

/** `life_safety`: escalated during the call. `safety_review`: an indicator was found in the transcript afterwards. */
export type SafetyFlag = 'life_safety' | 'safety_review' | (string & {})

export interface Me {
  userId: string
  tenantId: string
  /** Null if the business has no profile yet. */
  businessName: string | null
  /** IANA time zone of the business, for showing times in its local time. Null without a profile. */
  timeZone: string | null
  /** False while the business has no address for urgent and safety alert emails. */
  notificationsConfigured: boolean
  /** The member's role in this business (business-team). */
  role: MemberRole
  /** What kind of business it is (business-types). */
  businessType: BusinessType
}

export type BusinessType = 'home_services' | 'restaurant'

export type MemberRole = 'owner' | 'staff'

/** GET /api/session: who is signed in and their businesses; answered without a membership (tenant-onboarding). */
export interface SessionInfo {
  userId: string
  platformAdmin: boolean
  businesses: { tenantId: string; name: string; role: MemberRole; businessType: BusinessType }[]
}

export interface ConversationListItem {
  id: string
  startedAtUtc: string
  /** Masked to the last four digits, for example "***0123". */
  callerNumber: string
  durationSeconds: number | null
  trade: string | null
  urgency: Urgency | null
  /** Null until the call's end-of-call report has been stored. */
  outcome: Outcome | null
  safetyFlags: SafetyFlag[]
  /** From the call's booking or callback request; null without one. */
  callerName: string | null
  /** The intake category in words, for example "Active water leak". */
  problem: string | null
}

/** One period's headline figures (business-overview spec). */
export interface OverviewFigures {
  calls: number
  booked: number
  callbacks: number
  safety: number
  abandoned: number
  afterHours: number
  /** Null when no call in the period has measured timing. */
  averageReplyMs: number | null
}

export type FollowUpReason = 'safety_escalated' | 'transfer_not_answered' | 'alert_not_sent' | 'callback_requested'

export interface FollowUpCall {
  id: string
  startedAtUtc: string
  reason: FollowUpReason
  callerName: string | null
  /** Masked, for example "***6295". */
  callerNumber: string
  problem: string | null
}

/** GET /api/overview: today and the last 7 days, in the business's time zone. */
export interface Overview {
  timeZone: string | null
  today: OverviewFigures
  week: OverviewFigures
  /** Always 7 days, oldest first; dates are local, yyyy-MM-dd. */
  perDay: { date: string; calls: number }[]
  followUp: FollowUpCall[]
  recent: ConversationListItem[]
  businessNumber: string | null
}

/** Search and filters for the call list (call-search spec). */
export interface CallFilters {
  q?: string
  outcome?: Outcome
  urgency?: Urgency
  safety?: boolean
  /** Local dates, yyyy-MM-dd, both included. */
  from?: string
  to?: string
}

export interface ConversationListPage {
  items: ConversationListItem[]
  /** Opaque; pass it back as `cursor` for the next page. Null on the last page. */
  nextCursor: string | null
  /** A search stopped at the scan limit: older calls were not searched yet (nextCursor continues). */
  scanLimitReached?: boolean
}

export interface TranscriptTurn {
  speaker: 'caller' | 'assistant'
  text: string
  offsetSeconds: number
}

export interface ReportedAnswer {
  questionId: string
  label: string
  value: string | null
  uncertain: boolean
}

/** What the caller reported. Never a diagnosis. */
export interface ServiceSummary {
  trade: string | null
  categoryId: string | null
  categoryLabel: string | null
  urgency: Urgency | null
  safetyFlags: SafetyFlag[]
  escalatedRuleId: string | null
  answers: ReportedAnswer[]
  unansweredOptional: string[]
  technicianSummary: string
}

export interface LinkedAppointment {
  id: string
  startLocal: string
  endLocal: string
  spoken: string
  status: 'confirmed'
  customerName: string
  customerPhone: string
  serviceAddress: string
}

export interface LinkedLead {
  id: string
  name: string | null
  phone: string | null
  urgency: Urgency | null
  serviceAddress: string | null
  description: string | null
  safetyFlags: SafetyFlag[]
}

/** Alert emails to the business, and (`*_confirmation`) texts to the caller. */
export type NotificationKind =
  | 'safety'
  | 'urgent_booking'
  | 'urgent_callback'
  | 'transfer_requested'
  | 'booking_confirmation'
  | 'callback_confirmation'
  | 'order_placed'
  | 'order_confirmation'
  | 'order_ready'
  | 'order_pickup_changed'
  | 'order_pickup_changed_text'

/** An alert email to the business, or a confirmation text to the caller, for this call. */
export interface ConversationNotification {
  kind: NotificationKind
  status: 'sending' | 'sent' | 'failed' | 'skipped'
  /** Set when sent. */
  sentAtUtc: string | null
  /** How many addresses it was sent to. */
  recipients: number
  /**
   * Why it was not sent: `no_address`, `no_sender`, `no_consent`, `no_number`, `opted_out`, or a delivery failure
   * (`unavailable`, `throttled`, `rejected`, `timeout`).
   */
  reason: string | null
}

/** The caller's request to speak to a person (live-transfer spec). */
export interface CallTransfer {
  /** `transferring`: handed to the business's transfer number (whether someone answered is not always known). */
  status: 'transferring' | 'not_answered' | 'failed' | 'refused'
  /** When the caller asked. */
  atUtc: string
  /** For example `outside_hours`, `no_transfer_number`, `no_answer`, `busy`, `caller_hung_up`, `platform_failed`. */
  reason: string | null
}

/** A call's turn timing from the voice platform, in ms. `null`: not measured (unknown), not 0. */
export interface CallLatency {
  /** Assistant replies the platform timed. */
  turns: number
  turnAverageMs: number | null
  turnMaxMs: number | null
  transcriberAverageMs: number | null
  endpointingAverageMs: number | null
  modelAverageMs: number | null
  voiceAverageMs: number | null
}

export interface ConversationDetail {
  id: string
  startedAtUtc: string
  endedAtUtc: string | null
  durationSeconds: number | null
  endedReason: string | null
  callerNumber: string | null
  outcome: Outcome | null
  safetyFlags: SafetyFlag[]
  transcriptTruncated: boolean
  transcript: TranscriptTurn[]
  summary: ServiceSummary | null
  appointment: LinkedAppointment | null
  lead: LinkedLead | null
  notifications: ConversationNotification[]
  transfer: CallTransfer | null
  /** Null when the end-of-call report had no timing. */
  latency: CallLatency | null
  /** A restaurant call's placed order; null or absent without one. */
  order?: LinkedOrder | null
}

/** The business's calendar connection (calendar-integration spec). Never contains a token. */
export interface CalendarStatus {
  connected: boolean
  /** For example "google". Null when not connected. */
  provider: string | null
  calendarId: string | null
  calendarName: string | null
  /** "reconnect_needed": the provider rejected the stored access; calls offer callbacks until reconnected. */
  status: 'connected' | 'reconnect_needed' | null
  connectedAtUtc: string | null
}

export interface CalendarInfo {
  id: string
  name: string
  primary: boolean
}

export type Weekday = 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday' | 'sunday'

/** One opening interval in the business's time zone, times as HH:mm. */
export interface SettingsHours {
  day: Weekday
  opens: string
  closes: string
}

/** The business's settings as the Settings page edits them (business-settings, docs/api.md). */
export interface BusinessSettings {
  businessName: string
  timeZone: string
  hours: SettingsHours[]
  serviceAreaDescription: string
  servicedPostalCodes: string[]
  greeting: string
  approvedGuidance: string
  additionalInstructions: string
  enabledTrades: string[]
  notificationEmails: string[]
  transferNumber: string | null
  /** Null: transfers follow the opening hours. */
  transferHours: SettingsHours[] | null
  /** Read-only: fixed when the business is created. Absent on a save keeps it. */
  businessType?: BusinessType
  /** Restaurants only: phone orders (phone-ordering). Null before first set; absent on a save keeps it. */
  ordering?: OrderingSettings | null
  /** natural-greeting: say "AI assistant" in the first words. Absent (an older server) reads as on. */
  announceAi?: boolean
}

/** A restaurant's phone-order settings; money in cents, the tax rate in basis points (825 is 8.25%). */
export interface OrderingSettings {
  acceptingOrders: boolean
  taxRateBasisPoints: number
  prepMinutes: number
  lastOrderMinutesBeforeClose: number
  maxItems: number
  maxTotalCents: number
  /** ordering-hours: while closed but opening later today, take orders for pickup after opening. */
  acceptOrdersAhead: boolean
}

/** A line of a placed order, as it was placed. */
export interface OrderLine {
  itemName: string
  quantity: number
  choices: string[]
  note: string | null
  /** The note names an allergy: shown highlighted, as in the kitchen email. */
  allergy: boolean
  lineTotalCents: number
}

/** The call's placed phone order. */
export interface LinkedOrder {
  id: string
  /** For example "C-101". */
  number: string
  status: string
  /** In the restaurant's time zone, with its offset. */
  pickupLocal: string
  lines: OrderLine[]
  subtotalCents: number
  taxCents: number
  totalCents: number
  taxRateBasisPoints: number
  customerName: string
  customerPhone: string
}

export interface SettingsLimits {
  businessName: number
  greeting: number
  serviceAreaDescription: number
  approvedGuidance: number
  additionalInstructions: number
  servicedPostalCodes: number
  notificationEmails: number
}

export interface SettingsView {
  version: number
  updatedAtUtc: string | null
  /** Who saved last: never another member's id. 'platform' is the admin area; null is the seed command. */
  updatedBy: 'self' | 'other' | 'platform' | null
  greetingAsSpoken: string
  limits: SettingsLimits
  availableTrades: string[]
  settings: BusinessSettings
}

export type InvitationStatus = 'pending' | 'accepted' | 'revoked' | 'expired'

export interface InvitationView {
  inviteId: string
  email: string
  role: MemberRole
  status: InvitationStatus
  sentAtUtc: string
  expiresAtUtc: string
  emailSent: boolean
  acceptedAtUtc: string | null
}

/** A new or re-sent invitation. The link is only ever in this response. */
export interface SentInvitation {
  invitation: InvitationView
  link: string
}

export interface TeamMember {
  userId: string
  email: string | null
  role: MemberRole
  joinedAtUtc: string | null
  /** Whether this is the signed-in user. */
  you: boolean
}

export interface Team {
  members: TeamMember[]
  invitations: InvitationView[]
}

export interface InvitationPreview {
  businessName: string
  role: MemberRole
  expiresAtUtc: string
}

export interface AdminBusiness {
  tenantId: string
  name: string
  createdAtUtc: string | null
  /** 0 until the invited owner joins. */
  owners: number
  phoneNumber: string | null
  type: BusinessType
}

// --- The restaurant menu (restaurant-menu, docs/api.md) ---

export interface ChoiceOption {
  id: string
  name: string
  /** Added to the item's price when picked; may be negative. Cents. */
  priceDeltaCents: number
}

/** Pick at least `min` and at most `max` options; `min` of 1 or more makes it required. */
export interface ChoiceGroup {
  id: string
  name: string
  min: number
  max: number
  options: ChoiceOption[]
}

export interface MenuItem {
  id: string
  name: string
  description: string | null
  priceCents: number
  tags: string[]
  available: boolean
  availableHours: { day: Weekday; opens: string; closes: string }[] | null
  choiceGroups: ChoiceGroup[]
  /** True: this dish does not get its category's choices (category-choices). */
  skipCategoryChoices?: boolean
}

export interface MenuCategory {
  id: string
  name: string
  items: MenuItem[]
  /** Choices for every dish in the category, such as a spice level (category-choices). */
  choiceGroups?: ChoiceGroup[]
}

export interface Menu {
  categories: MenuCategory[]
}

export type SavedBy = 'self' | 'other' | 'platform' | null

export interface LiveMenu {
  /** Null before the first publish. */
  version: number | null
  publishedAtUtc: string | null
  publishedBy: SavedBy
  menu: Menu
  soldOutToday: string[]
}

export interface MenuChanges {
  added: string[]
  changed: string[]
  removed: string[]
  count: number
}

export interface MenuDraft {
  version: number
  updatedAtUtc: string | null
  updatedBy: SavedBy
  menu: Menu
  changes: MenuChanges
  /** The draft is what is live: nothing to publish. */
  published: boolean
  liveVersion: number | null
}

export interface MenuVersion {
  version: number
  publishedAtUtc: string
  publishedBy: SavedBy
}

export interface MenuImportPreview {
  menu: Menu
  categories: number
  items: number
  errors: { row: number | null; message: string }[]
}

export type MenuImportMode = 'replace' | 'add'

/** An order's place in the kitchen (kitchen-orders K1): New (`placed`) → accepted → ready → picked up, or cancelled. */
export type OrderStatus = 'placed' | 'accepted' | 'ready' | 'picked_up' | 'cancelled'

export type CancelReason = 'caller_cancelled' | 'item_unavailable' | 'other'

/** An order as the kitchen screen shows it (GET /api/orders). Money in cents. */
/** Why a restaurant should call a caller back (kitchen-callbacks). */
export type CallbackReason = 'order_not_finished' | 'person_not_reached' | 'change_order' | 'cancel_order' | 'other'

/** A caller to call back, as the Orders page shows it. */
export interface CallbackTask {
  id: string
  conversationId: string
  reason: CallbackReason
  label: string
  note: string | null
  orderNumber: string | null
  customerName: string | null
  phone: string
  createdAtUtc: string
  status: 'open' | 'done'
  version: number
  doneAtUtc: string | null
}

export interface KitchenOrder {
  id: string
  number: string
  status: OrderStatus
  /** Sent back with a change: a change based on an older version is refused (409). */
  version: number
  placedAtUtc: string
  /** In the restaurant's time zone, with its offset. */
  pickupLocal: string
  acceptedAtUtc: string | null
  readyAtUtc: string | null
  pickedUpAtUtc: string | null
  cancelledAtUtc: string | null
  cancelReason: CancelReason | null
  lines: OrderLine[]
  subtotalCents: number
  taxCents: number
  totalCents: number
  customerName: string
  customerPhone: string
  /** The caller agreed to texts: marking it ready texts them. */
  textConsent: boolean
  conversationId: string
  /** The pickup time before the caller changed it on the call; null if never changed. */
  pickupChangedFrom?: string | null
}

/** A local day's orders, newest first, and what was sold (cancelled left out). */
export interface OrderBoard {
  date: string
  timeZone: string
  summary: { orders: number; revenueCents: number }
  orders: KitchenOrder[]
}
