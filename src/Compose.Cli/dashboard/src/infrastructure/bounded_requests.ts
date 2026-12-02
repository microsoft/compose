////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/bounded_requests.ts
//
//  Abstract:
//      Shared bounded browser request fan-out.
//

/** Runs asynchronous work with bounded concurrency. */
export async function runBoundedRequests<T>(
  items: T[],
  worker: (item: T) => Promise<void>,
  limit = 4): Promise<void> {
  const queue = [...items];
  const runners = Array.from({ length: Math.min(limit, queue.length) }, async () => {
    while (queue.length > 0) await worker(queue.shift()!);
  });
  await Promise.all(runners);
}
