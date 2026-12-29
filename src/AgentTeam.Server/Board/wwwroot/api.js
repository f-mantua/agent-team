// REST calls for the board, always with the board token as bearer (research.md R2).

/** 401/403 from the server: the board link is not valid (any more) for this project. */
export class UnauthorizedError extends Error {}

/** Any other error response; `code` and `message` come from the server's error body (`details`: the whole body). */
export class ApiError extends Error {
  constructor(status, code, message, details = null) {
    super(message || `HTTP ${status}`);
    this.status = status;
    this.code = code;
    this.details = details;
  }
}

/** The answer token is not accepted (expired, revoked, never valid): the board link itself may still work. */
export class AnswerUnauthorizedError extends Error {}

/**
 * Calls under /api/v2/projects/{projectId}; paths are relative to it ('' is the project itself).
 * `use(projectId, token)` points the same api at another project (the project switcher, 006 US5): modules keep
 * their reference and every later call goes to the new project with its own token.
 */
export function createApi(initialProjectId, initialToken, initialAnswerToken = null) {
  let token = initialToken;
  let activeProject = initialProjectId;
  let answerToken = initialAnswerToken;
  let writeToken = null;
  let base = `/api/v2/projects/${encodeURIComponent(initialProjectId)}`;

  async function request(method, path, body) {
    const headers = { Authorization: `Bearer ${method === "POST" ? writeToken : token}`, Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    const res = await fetch(base + path, {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
    });
    if (res.status === 401 || res.status === 403) {
      throw new UnauthorizedError(`HTTP ${res.status}`);
    }
    if (!res.ok) {
      const error = await res.json().catch(() => null);
      throw new ApiError(res.status, error?.code, error?.message, error);
    }
    return res.status === 204 ? null : res.json();
  }

  /**
   * Answers a question to the human with the ANSWER token (never the board token; research.md R2, R3). The browser adds
   * the `Origin` header, which the server compares with its own. 401, and 403 other than the origin/addressee checks,
   * mean the answer link is no good (AnswerUnauthorizedError); other errors (409 already_answered, question_expired…)
   * are ApiError with their code.
   */
  async function answer(path, body) {
    const res = await fetch(base + path, {
      method: 'POST',
      headers: { Authorization: `Bearer ${answerToken}`, Accept: 'application/json', 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
      cache: 'no-store',
    });
    if (res.ok) return res.status === 204 ? null : res.json().catch(() => null);
    const error = await res.json().catch(() => null);
    const refusal = error?.code === 'forbidden_origin' || error?.code === 'forbidden';
    if (res.status === 401 || (res.status === 403 && !refusal)) throw new AnswerUnauthorizedError(`HTTP ${res.status}`);
    throw new ApiError(res.status, error?.code, error?.message, error);
  }

  return {
    get base() {
      return base;
    },
    get token() {
      return token;
    },
    get answerToken() {
      return answerToken;
    },
    get projectId() { return activeProject; },
    get canWrite() { return Boolean(writeToken); },
    use(projectId, newToken, newAnswerToken = null, grant = null) {
      writeToken = grant;
      activeProject = projectId;
      base = `/api/v2/projects/${encodeURIComponent(projectId)}`;
      token = newToken;
      answerToken = newAnswerToken;
    },
    /** The answer link no longer works: later answers are not even tried. */
    dropAnswerToken() {
      answerToken = null;
    },
    answer: (id, text) => answer(`/questions/${encodeURIComponent(id)}/answer`, { body: text }),
    block: (id) => answer(`/permissions/${encodeURIComponent(id)}/answer`, { verdict: 'block' }),
    get: (path) => request('GET', path),
    post: (path, body) => request('POST', path, body ?? {}),
    del: (path) => request('DELETE', path),
  };
}
