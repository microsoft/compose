// Copyright (C) Microsoft. All rights reserved.

export class RuntimeError extends Error {
  constructor(readonly code: string, message: string, readonly cliVersion?: string) {
    super(message);
    this.name = "RuntimeError";
  }
}
