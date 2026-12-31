// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpEventSourceCollection.cs
// Repository:  https://github.com/sisk-http/core

using System.Collections;

namespace Sisk.Core.Http.Streams {
    /// <summary>
    /// Provides a managed object to manage <see cref="HttpRequestEventSource"/> connections.
    /// </summary>
    public sealed class HttpEventSourceCollection : IReadOnlyCollection<HttpRequestEventSource> {
        internal List<HttpRequestEventSource> _eventSources = new List<HttpRequestEventSource> ();

        /// <summary>
        /// Represents an event that is fired when an <see cref="HttpRequestEventSource"/> is registered in this collection.
        /// </summary>
        public event EventSourceRegistrationHandler? OnEventSourceRegistered;

        /// <summary>
        /// Represents an event that is fired when an <see cref="HttpRequestEventSource"/> is closed and removed from this collection.
        /// </summary>
        public event EventSourceUnregistrationHandler? OnEventSourceUnregistration;

        internal HttpEventSourceCollection () {
        }

        internal void UnregisterEventSource ( HttpRequestEventSource eventSource ) {
            lock (_eventSources) {
                if (_eventSources.Remove ( eventSource ) && OnEventSourceUnregistration != null) {
                    OnEventSourceUnregistration ( this, eventSource );
                }
            }
        }

        internal void RegisterEventSource ( HttpRequestEventSource src ) {
            // only register identified event sources
            if (src.Identifier != null) {
                lock (_eventSources) {
                    HttpRequestEventSource [] toClose = FindUnsafe ( p => p == src.Identifier );
                    foreach (HttpRequestEventSource ev in toClose) {
                        ev.Close ();
                    }
                    _eventSources.Add ( src );
                }
                OnEventSourceRegistered?.Invoke ( this, src );
            }
        }

        /// <summary>
        /// Gets an number indicating the amount of active event source connections.
        /// </summary>
        public int ActiveConnections {
            get {
                lock (_eventSources) {
                    return ActiveConnectionsUnsafe ();
                }
            }
        }

        /// <inheritdoc/>
        public int Count {
            get {
                lock (_eventSources) {
                    return _eventSources.Count;
                }
            }
        }

        /// <summary>
        /// Gets the event source connection for the specified identifier.
        /// </summary>
        /// <param name="identifier">The event source identifier.</param>
        public HttpRequestEventSource? GetByIdentifier ( string identifier ) {
            lock (_eventSources) {
                return GetByIdentifierUnsafe ( identifier );
            }
        }

        /// <summary>
        /// Gets all actives <see cref="HttpRequestEventSource"/> instances that matches their identifier predicate.
        /// </summary>
        /// <param name="predicate">The expression on the an non-empty event source identifier.</param>
        public HttpRequestEventSource [] Find ( Func<string, bool> predicate ) {
            lock (_eventSources) {
                return FindUnsafe ( predicate );
            }
        }

        /// <summary>
        /// Gets all actives <see cref="HttpRequestEventSource"/> instances.
        /// </summary>
        public HttpRequestEventSource [] All () {
            lock (_eventSources) {
                return AllUnsafe ();
            }
        }

        // 2026-12-31: helpers assume lock (_eventSources) is already held; public readers lock once so enumeration never observes a live List mutation (SISK-REALTIME-COLLECTION-ENUM-001).
        private int ActiveConnectionsUnsafe () {
            return _eventSources.Count ( ev => ev.IsActive );
        }

        private HttpRequestEventSource? GetByIdentifierUnsafe ( string identifier ) {
            return _eventSources.Where ( es => es.Identifier == identifier ).FirstOrDefault ();
        }

        private HttpRequestEventSource [] FindUnsafe ( Func<string, bool> predicate ) {
            return _eventSources.Where ( e => {
                if (!e.IsActive || e.Identifier is null)
                    return false;
                return predicate ( e.Identifier );
            } ).ToArray ();
        }

        private HttpRequestEventSource [] AllUnsafe () {
            return _eventSources.Where ( e => e.IsActive ).ToArray ();
        }

        /// <summary>
        /// Closes and disposes all registered and active <see cref="HttpRequestEventSource"/> in this collections.
        /// </summary>
        public void DropAll () {
            HttpRequestEventSource [] allEventSources;

            lock (_eventSources) {
                allEventSources = _eventSources.ToArray ();
                _eventSources.Clear ();
            }

            foreach (HttpRequestEventSource es in allEventSources)
                es.Dispose ();
        }

        /// <inheritdoc/>
        public IEnumerator<HttpRequestEventSource> GetEnumerator () {
            // 2026-12-31: snapshot under lock; returning a live filtered enumerator threw InvalidOperationException when a source unregistered mid-enumeration (SISK-REALTIME-COLLECTION-ENUM-001).
            lock (_eventSources) {
                HttpRequestEventSource [] snapshot = _eventSources.Where ( e => e.IsActive ).ToArray ();
                return ((IEnumerable<HttpRequestEventSource>) snapshot).GetEnumerator ();
            }
        }

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator () {
            return GetEnumerator ();
        }
    }

    /// <summary>
    /// Represents an function that is called when an <see cref="HttpEventSourceCollection"/> registers an new event source connection.
    /// </summary>
    /// <param name="sender">Represents the caller <see cref="HttpEventSourceCollection"/> object.</param>
    /// <param name="eventSource">Represents the registered <see cref="HttpRequestEventSource"/> event source connection.</param>
    public delegate void EventSourceRegistrationHandler ( object sender, HttpRequestEventSource eventSource );

    /// <summary>
    /// Represents an function that is called when an <see cref="HttpEventSourceCollection"/> is removed and had their connection closed.
    /// </summary>
    /// <param name="sender">Represents the caller <see cref="HttpEventSourceCollection"/> object.</param>
    /// <param name="eventSource">Represents the closed <see cref="HttpRequestEventSource"/> event source connection.</param>
    public delegate void EventSourceUnregistrationHandler ( object sender, HttpRequestEventSource eventSource );
}