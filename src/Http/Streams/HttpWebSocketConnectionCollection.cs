// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpWebSocketConnectionCollection.cs
// Repository:  https://github.com/sisk-http/core

using System.Collections;

namespace Sisk.Core.Http.Streams {

    /// <summary>
    /// Provides a managed object to manage <see cref="HttpWebSocket"/> connections.
    /// </summary>
    public sealed class HttpWebSocketConnectionCollection : IReadOnlyCollection<HttpWebSocket> {
        internal List<HttpWebSocket> _ws = new List<HttpWebSocket> ();

        // 2026-12-31: callers must hold lock (_ws); public readers take the lock or materialize a snapshot so enumeration never observes a live List mutation.
        IEnumerable<HttpWebSocket> ActiveConnectionsEnumerableUnsafe => _ws.Where ( ws => !ws.IsClosed );

        /// <summary>
        /// Represents an event that is fired when an <see cref="HttpWebSocket"/> is registered in this collection.
        /// </summary>
        public event WebSocketRegistrationHandler? OnWebSocketRegister;

        /// <summary>
        /// Represents an event that is fired when an <see cref="HttpWebSocket"/> is closed and removed from this collection.
        /// </summary>
        public event WebSocketRegistrationHandler? OnWebSocketUnregister;

        internal HttpWebSocketConnectionCollection () { }

        internal void RegisterWebSocket ( HttpWebSocket src ) {
            if (src._identifier != null) {
                lock (_ws) {
                    // close another websockets with same identifier
                    HttpWebSocket [] wsId = FindUnsafe ( s => s == src._identifier );
                    foreach (HttpWebSocket ws in wsId) {
                        _ws.Remove ( ws );
                        ws.Dispose ();
                    }
                    _ws.Add ( src );
                }
                OnWebSocketRegister?.Invoke ( this, src );
            }
        }

        internal void UnregisterWebSocket ( HttpWebSocket ws ) {
            lock (_ws) {
                if (_ws.Remove ( ws ) && OnWebSocketUnregister != null) {
                    OnWebSocketUnregister ( this, ws );
                }
            }
        }

        /// <summary>
        /// Gets the Web Sockect connection for the specified identifier.
        /// </summary>
        /// <param name="identifier">The Web Socket identifier.</param>
        public HttpWebSocket? GetByIdentifier ( string identifier ) {
            lock (_ws) {
                return GetByIdentifierUnsafe ( identifier );
            }
        }

        /// <summary>
        /// Gets all actives <see cref="HttpWebSocket"/> instances that matches their identifier predicate.
        /// </summary>
        /// <param name="predicate">The expression on the an non-empty Web Socket identifier.</param>
        public HttpWebSocket [] Find ( Func<string, bool> predicate ) {
            lock (_ws) {
                return FindUnsafe ( predicate );
            }
        }

        /// <summary>
        /// Gets all actives <see cref="HttpWebSocket"/> instances.
        /// </summary>
        public HttpWebSocket [] All () {
            lock (_ws) {
                return AllUnsafe ();
            }
        }

        private HttpWebSocket? GetByIdentifierUnsafe ( string identifier ) {
            return ActiveConnectionsEnumerableUnsafe.Where ( es => es.Identifier == identifier ).FirstOrDefault ();
        }

        private HttpWebSocket [] FindUnsafe ( Func<string, bool> predicate ) {
            return ActiveConnectionsEnumerableUnsafe.Where ( e => e.Identifier != null && predicate ( e.Identifier ) ).ToArray ();
        }

        private HttpWebSocket [] AllUnsafe () {
            return ActiveConnectionsEnumerableUnsafe.ToArray ();
        }

        /// <summary>
        /// Gets an number indicating the amount of active web socket connections.
        /// </summary>
        public int ActiveConnections {
            get {
                lock (_ws) {
                    return ActiveConnectionsEnumerableUnsafe.Count ();
                }
            }
        }

        /// <inheritdoc/>
        public int Count {
            get {
                lock (_ws) {
                    return _ws.Count;
                }
            }
        }

        /// <summary>
        /// Closes all registered and active <see cref="HttpWebSocket"/> in this collections.
        /// </summary>
        public void DropAll () {
            lock (_ws) {
                HttpWebSocket [] allWs = _ws.ToArray ();
                _ws.Clear ();

                foreach (HttpWebSocket es in allWs)
                    es.Dispose ();
            }
        }

        /// <inheritdoc/>
        public IEnumerator<HttpWebSocket> GetEnumerator () {
            // 2026-12-31: snapshot under lock; returning the live List enumerator threw InvalidOperationException when a connection unregistered mid-enumeration (SISK-REALTIME-COLLECTION-ENUM-001).
            lock (_ws) {
                return ((IEnumerable<HttpWebSocket>) _ws.ToArray ()).GetEnumerator ();
            }
        }

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator () {
            return GetEnumerator ();
        }
    }

    /// <summary>
    /// Represents an function that is called when an <see cref="HttpWebSocketConnectionCollection"/> registers an new web socket connection.
    /// </summary>
    /// <param name="sender">Represents the caller <see cref="HttpWebSocketConnectionCollection"/> object.</param>
    /// <param name="ws">Represents the registered <see cref="HttpWebSocket"/> web socket connection.</param>
    public delegate void WebSocketRegistrationHandler ( object sender, HttpWebSocket ws );

    /// <summary>
    /// Represents an function that is called when an <see cref="HttpWebSocketConnectionCollection"/> is removed and had it's connection closed.
    /// </summary>
    /// <param name="sender">Represents the caller <see cref="HttpWebSocketConnectionCollection"/> object.</param>
    /// <param name="ws">Represents the closed <see cref="HttpWebSocket"/> web socket connection.</param>
    public delegate void WebSocketUnregistrationHandler ( object sender, HttpWebSocket ws );
}
