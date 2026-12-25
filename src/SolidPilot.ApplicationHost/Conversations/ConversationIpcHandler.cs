using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Core.Conversations;

namespace SolidPilot.ApplicationHost.Conversations
{
    /// <summary>
    /// Handles conversation CRUD IPC requests via ConversationPersistenceService.
    /// Contains NO SQL; maps Core records to transport DTOs only.
    /// </summary>
    public sealed class ConversationIpcHandler
    {
        private readonly ConversationPersistenceService _persistence;

        public ConversationIpcHandler(ConversationPersistenceService persistence)
        {
            _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        }

        public async Task<bool> TryHandleAsync(IpcEnvelope envelope, Func<IpcEnvelope, Task> sendAsync)
        {
            switch (envelope.MessageType)
            {
                case IpcMessageTypes.CreateConversation:
                case IpcMessageTypes.ListConversations:
                case IpcMessageTypes.GetConversation:
                case IpcMessageTypes.RenameConversation:
                case IpcMessageTypes.DeleteConversation:
                    await HandleCoreAsync(envelope, sendAsync).ConfigureAwait(false);
                    return true;
                default:
                    return false;
            }
        }

        private async Task HandleCoreAsync(IpcEnvelope envelope, Func<IpcEnvelope, Task> sendAsync)
        {
            using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                CancellationToken ct = timeoutCts.Token;
                try
                {
                    switch (envelope.MessageType)
                    {
                        case IpcMessageTypes.CreateConversation:
                        {
                            var p = IpcMessageCodec.GetPayload<CreateConversationRequestPayload>(envelope);
                            var created = await _persistence.CreateConversationAsync(p.ConversationId, p.Title, p.ModelId, ct).ConfigureAwait(false);
                            var page = await _persistence.GetConversationAsync(created.Id, 1, null, ct).ConfigureAwait(false);
                            await sendAsync(IpcMessageCodec.Create(
                                IpcMessageTypes.ConversationCreated,
                                envelope.RequestId,
                                MapHistory(page),
                                envelope.ConversationId)).ConfigureAwait(false);
                            break;
                        }

                        case IpcMessageTypes.ListConversations:
                        {
                            var p = IpcMessageCodec.GetPayload<ListConversationsRequestPayload>(envelope);
                            var page = await _persistence.ListConversationsAsync(p.Limit, p.Offset, ct).ConfigureAwait(false);
                            var dto = new List<ConversationSummaryDto>();
                            foreach (var item in page.Items) dto.Add(MapSummary(item));
                            await sendAsync(IpcMessageCodec.Create(
                                IpcMessageTypes.ConversationListResponse,
                                envelope.RequestId,
                                new ListConversationsResponsePayload { Conversations = dto, TotalCount = page.TotalCount },
                                envelope.ConversationId)).ConfigureAwait(false);
                            break;
                        }

                        case IpcMessageTypes.GetConversation:
                        {
                            var p = IpcMessageCodec.GetPayload<GetConversationRequestPayload>(envelope);
                            var page = await _persistence.GetConversationAsync(p.ConversationId, p.Limit, p.Offset, ct).ConfigureAwait(false);
                            await sendAsync(IpcMessageCodec.Create(
                                IpcMessageTypes.ConversationDetails,
                                envelope.RequestId,
                                MapHistory(page),
                                envelope.ConversationId)).ConfigureAwait(false);
                            break;
                        }

                        case IpcMessageTypes.RenameConversation:
                        {
                            var p = IpcMessageCodec.GetPayload<RenameConversationRequestPayload>(envelope);
                            var rec = await _persistence.RenameConversationAsync(p.ConversationId, p.Title, ct).ConfigureAwait(false);
                            await sendAsync(IpcMessageCodec.Create(
                                IpcMessageTypes.ConversationRenamed,
                                envelope.RequestId,
                                new RenameConversationResponsePayload { Conversation = MapSummary(rec) },
                                envelope.ConversationId)).ConfigureAwait(false);
                            break;
                        }

                        case IpcMessageTypes.DeleteConversation:
                        {
                            var p = IpcMessageCodec.GetPayload<DeleteConversationRequestPayload>(envelope);
                            string idEcho = p.ConversationId;
                            bool deleted = await _persistence.DeleteConversationAsync(p.ConversationId, ct).ConfigureAwait(false);
                            await sendAsync(IpcMessageCodec.Create(
                                IpcMessageTypes.ConversationDeleted,
                                envelope.RequestId,
                                new DeleteConversationResponsePayload { ConversationId = idEcho, Deleted = deleted },
                                envelope.ConversationId)).ConfigureAwait(false);
                            break;
                        }
                    }
                }
                catch (ConversationPersistenceException cpe)
                {
                    await SafeSendErrorAsync(sendAsync, envelope.RequestId, cpe.Code, cpe.Message).ConfigureAwait(false);
                }
                catch (IpcProtocolException ipe)
                {
                    await SafeSendErrorAsync(sendAsync, envelope.RequestId, ipe.ErrorCode, ipe.Message).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    int? sqliteCode = ex is SqliteException se ? (int?)se.SqliteErrorCode : null;
                    DiagnosticLogger.Write("conversation_crud_failed", ex.GetType().Name, sqliteCode, envelope.MessageType);
                    string message = ex is OperationCanceledException
                        ? "Операция с локальной историей превысила время ожидания (блокировка базы данных)."
                        : "Ошибка локального хранилища истории (" + ex.GetType().Name + "). Операция не выполнена.";
                    await SafeSendErrorAsync(sendAsync, envelope.RequestId, "StorageError", message).ConfigureAwait(false);
                }
            }
        }

        private static async Task SafeSendErrorAsync(Func<IpcEnvelope, Task> sendAsync, string requestId, string code, string message)
        {
            try
            {
                await sendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.OperationFailed,
                    requestId,
                    new OperationFailedPayload { ErrorCode = code, Message = message })).ConfigureAwait(false);
            }
            catch
            {
                // Client pipe closed — nothing to deliver.
            }
        }

        private static ConversationSummaryDto MapSummary(ConversationRecord r)
        {
            return new ConversationSummaryDto
            {
                ConversationId = r.Id,
                Title = r.Title,
                CreatedUtc = r.CreatedUtc,
                UpdatedUtc = r.UpdatedUtc,
                LastMessageUtc = r.LastMessageUtc,
                LastModel = r.LastModel,
                MessageCount = r.MessageCount
            };
        }

        private static ConversationHistoryPayload MapHistory(ConversationHistoryPage page)
        {
            var list = new List<ConversationMessageDto>();
            foreach (var m in page.Messages)
            {
                // Defensive wire bound: a single oversized message never exceeds MaxMessageBytes (DB stores full text).
                string content = m.Content ?? string.Empty;
                bool truncatedForWire = content.Length > 400000;
                if (truncatedForWire) content = content.Substring(0, 400000);

                list.Add(new ConversationMessageDto
                {
                    MessageId = m.Id,
                    ConversationId = m.ConversationId,
                    Sequence = m.Sequence,
                    Role = m.Role,
                    Content = content,
                    ReasoningContent = truncatedForWire ? null : m.ReasoningContent,
                    Status = m.Status,
                    Model = m.Model,
                    FinishReason = m.FinishReason,
                    ErrorCategory = m.ErrorCategory,
                    ErrorMessage = m.ErrorMessage,
                    PromptTokens = m.PromptTokens,
                    CompletionTokens = m.CompletionTokens,
                    TotalTokens = m.TotalTokens,
                    CreatedUtc = m.CreatedUtc,
                    UpdatedUtc = m.UpdatedUtc,
                    RequestId = m.RequestId
                });
            }

            return new ConversationHistoryPayload
            {
                Conversation = MapSummary(page.Conversation),
                Messages = list,
                TotalMessages = page.TotalMessages,
                Offset = page.Offset,
                HasMore = page.HasMore || list.Count < page.Messages.Count
            };
        }
    }
}
