// Copyright (c) ktsu.dev
// All rights reserved.
// Licensed under the MIT license.

namespace ktsu.Sdk.Tasks;

using System;
using System.IO;
using System.Threading;

/// <summary>
/// How an attempt to take the cross-process style-config sync lock ended.
/// </summary>
internal enum StyleConfigLockOutcome
{
	/// <summary>The lock was taken normally.</summary>
	Acquired,

	/// <summary>A previous owner died holding the lock, and this thread took ownership of it.</summary>
	RecoveredAbandoned,

	/// <summary>Another owner held the lock for the whole timeout.</summary>
	TimedOut,

	/// <summary>The host could not create or open a named mutex.</summary>
	Unavailable,
}

/// <summary>
/// Takes the named mutex that serializes style-config writes across MSBuild nodes. Kept free of
/// MSBuild types so the locking behaviour can be unit tested directly.
/// </summary>
internal static class StyleConfigLock
{
	/// <summary>
	/// Waits for the named mutex, tolerating hosts where a named mutex is unavailable.
	/// </summary>
	/// <param name="name">The mutex name, from <see cref="StyleConfigContent.BuildMutexName"/>.</param>
	/// <param name="timeout">How long to wait before proceeding without the lock.</param>
	/// <param name="mutex">
	/// The mutex when one could be created, or null. The caller disposes it, and releases it first
	/// when <paramref name="held"/> is true.
	/// </param>
	/// <param name="held">Whether the calling thread owns <paramref name="mutex"/>.</param>
	/// <param name="error">The reason the lock was unavailable, for <see cref="StyleConfigLockOutcome.Unavailable"/>.</param>
	/// <returns>How the attempt ended.</returns>
	public static StyleConfigLockOutcome Acquire(string name, TimeSpan timeout, out Mutex? mutex, out bool held, out string? error)
	{
		mutex = null;
		held = false;
		error = null;

		try
		{
			mutex = new Mutex(false, name);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or WaitHandleCannotBeOpenedException)
		{
			error = exception.Message;
			return StyleConfigLockOutcome.Unavailable;
		}

		try
		{
			held = mutex.WaitOne(timeout);
			return held ? StyleConfigLockOutcome.Acquired : StyleConfigLockOutcome.TimedOut;
		}
		catch (AbandonedMutexException)
		{
			// A node died holding the lock. WaitOne still gave this thread ownership, so report it as
			// held: the caller must release it, or every other node waits out the full timeout on
			// every sync for as long as this thread lives. The files are still consistent because
			// every write is a whole-file write.
			held = true;
			return StyleConfigLockOutcome.RecoveredAbandoned;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
		{
			mutex.Dispose();
			mutex = null;
			error = exception.Message;
			return StyleConfigLockOutcome.Unavailable;
		}
	}
}
