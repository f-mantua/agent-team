// REST calls for the board, always with the board token as bearer (research.md R2).

/** 401/403 from the server: the board link is not valid (any more) for this project. */
export class UnauthorizedError extends Error {}

/** Any other error response; `code` and `message` come from the server's error body. */
export class ApiError extends Error {
  constructor(status, code, message) {
    super(message || `HTTP ${status}`);
    this.status = status;
    this.code = code;
  }
}

/**
 * Calls under /api/v1/projects/{projectId}; paths are relative to it ('' is the project itself).
 * `use(projectId, token)` points the same api at another project (the project switcher, 006 US5): modules keep
 * their reference and every later call goes to the new project with its own token.
 */
export function createApi(initialProjectId, initialToken) {
  let token = initialToken;
  let base = `/api/v1/projects/${encodeURIComponent(initialProjectId)}`;

  async function request(method, path, body) {
    const headers = { Authorization: `Bearer ${token}`, Accept: 'application/json' };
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
      throw new ApiError(res.status, error?.code, error?.message);
    }
    return res.status === 204 ? null : res.json();
  }

  return {
    get base() {
      return base;
    },
    get token() {
      return token;
    },
    use(projectId, newToken) {
      base = `/api/v1/projects/${encodeURIComponent(projectId)}`;
      token = newToken;
    },
    get: (path) => request('GET', path),
    post: (path, body) => request('POST', path, body ?? {}),
    del: (path) => request('DELETE', path),
  };
}
