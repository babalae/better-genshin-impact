using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.GameHosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>把现有服务抛出的异常归类为错误码；这些服务的可预期异常都带有可以展示的说明。</summary>
internal static class ExternalErrorTranslator
{
    /// <summary>转换一个异常，并写日志。</summary>
    /// <param name="logger">日志。</param>
    /// <param name="id">操作 ID。</param>
    /// <param name="exception">执行操作时的异常。</param>
    public static ExternalAccessException Translate(ILogger logger, string id, Exception exception)
    {
        logger.LogDebug(exception, "对外操作 {OperationId} 执行失败", id);
        switch (exception)
        {
            case GameConflictException conflict:
                return new ExternalAccessException(ExternalErrorCodes.Busy, conflict.Message,
                    new { account = conflict.Occupant.AccountId, place = conflict.Occupant.Place }, exception);
            case PuloniaRevisionConflictException:
                return new ExternalAccessException(ExternalErrorCodes.RevisionConflict, exception.Message, innerException: exception);
            case JsonException or Newtonsoft.Json.JsonException or ArgumentException or FormatException or InvalidDataException or PuloniaTaskValidationException:
                return new ExternalAccessException(ExternalErrorCodes.InvalidArgument, exception.Message, innerException: exception);
            case KeyNotFoundException:
                return new ExternalAccessException(ExternalErrorCodes.NotFound, exception.Message, innerException: exception);
            case InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException:
                return new ExternalAccessException(ExternalErrorCodes.OperationFailed, exception.Message, innerException: exception);
            default:
                logger.LogError(exception, "对外操作 {OperationId} 发生未预期的错误", id);
                return new ExternalAccessException(ExternalErrorCodes.InternalError, "发生未预期的错误，详情见日志。", innerException: exception);
        }
    }
}
