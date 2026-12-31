namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 手工维护的 OpenAPI 3.0 描述，覆盖外部访问服务的全部 HTTP 路由与 DTO；新增或修改路由、DTO、错误码时需同步更新。
/// </summary>
public static class BgiOpenApiDocument
{
    /// <summary>
    /// 生成 OpenAPI JSON 文档；服务地址使用当前监听端口，版本号取自产品版本。
    /// </summary>
    /// <param name="port">外部访问服务监听端口。</param>
    /// <param name="version">BetterGI 产品版本。</param>
    /// <returns>OpenAPI 3.0.3 JSON 文本。</returns>
    public static string Build(int port, string version)
        => DocumentTemplate
            .Replace("__PORT__", port.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("__VERSION__", version.Replace("\\", "\\\\").Replace("\"", "\\\""));

    /// <summary>
    /// OpenAPI 文档模板；__PORT__ 与 __VERSION__ 在生成时替换。
    /// </summary>
    private const string DocumentTemplate = """
{
  "openapi": "3.0.3",
  "info": {
    "title": "BetterGI External Access API",
    "description": "BetterGI 本机外部访问服务：快速运行、普通计划（Pulonia 计划）与触发器。除 WebSocket 日志外，所有 /api 与 /mcp 端点都要求 Bearer 令牌；错误响应统一为 { code, error }，code 为稳定错误码。",
    "version": "__VERSION__"
  },
  "servers": [
    { "url": "http://127.0.0.1:__PORT__" }
  ],
  "security": [
    { "bearerAuth": [] }
  ],
  "tags": [
    { "name": "基础", "description": "健康状态、版本与接口描述" },
    { "name": "快速运行", "description": "搜索条目、提交运行、查询与停止" },
    { "name": "普通计划", "description": "计划列表、预览、运行与停止" },
    { "name": "触发器", "description": "触发器状态与手动触发热键" }
  ],
  "paths": {
    "/api/v1/health": {
      "get": {
        "tags": ["基础"],
        "summary": "查询进程健康状态",
        "operationId": "getHealth",
        "responses": {
          "200": { "description": "健康状态", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiHealthDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/version": {
      "get": {
        "tags": ["基础"],
        "summary": "查询版本",
        "operationId": "getVersion",
        "responses": {
          "200": { "description": "版本信息", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiVersionDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/openapi.json": {
      "get": {
        "tags": ["基础"],
        "summary": "获取 OpenAPI 描述",
        "operationId": "getOpenApi",
        "responses": {
          "200": { "description": "OpenAPI 3.0.3 JSON 文档", "content": { "application/json": { "schema": { "type": "object" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/items": {
      "get": {
        "tags": ["快速运行"],
        "summary": "搜索或浏览快速运行条目",
        "operationId": "searchQuickRunItems",
        "parameters": [
          { "name": "query", "in": "query", "required": false, "description": "搜索文字；为空时按分类浏览", "schema": { "type": "string" } },
          { "name": "category", "in": "query", "required": false, "description": "分类：Characters、Weapons、Domains、Artifacts、Bosses、Specialties、Monsters、MineralsAndFood、Scripts", "schema": { "type": "string" } },
          { "name": "limit", "in": "query", "required": false, "description": "最多返回条数，默认 20，范围 1～200", "schema": { "type": "integer", "format": "int32", "default": 20 } }
        ],
        "responses": {
          "200": { "description": "搜索结果", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunSearchResultDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/runs": {
      "get": {
        "tags": ["快速运行"],
        "summary": "查询最近的快速运行（含已结束）",
        "operationId": "listQuickRunRuns",
        "parameters": [
          { "name": "limit", "in": "query", "required": false, "description": "最多返回条数，默认 20，范围 1～200", "schema": { "type": "integer", "format": "int32", "default": 20 } }
        ],
        "responses": {
          "200": { "description": "运行说明数组，按提交时间从新到旧", "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunRunDto" } } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      },
      "post": {
        "tags": ["快速运行"],
        "summary": "提交一次快速运行",
        "operationId": "startQuickRun",
        "requestBody": {
          "required": true,
          "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunStartRequest" } } }
        },
        "responses": {
          "200": { "description": "新提交的运行", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunStartResultDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/runs/batch": {
      "post": {
        "tags": ["快速运行"],
        "summary": "批量提交快速运行",
        "description": "按顺序逐项提交，单项失败不影响其他项；每项结果在 results 中给出成功时的 runId 或失败时的 code 与 error。",
        "operationId": "startQuickRunBatch",
        "requestBody": {
          "required": true,
          "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunBatchStartRequest" } } }
        },
        "responses": {
          "200": { "description": "逐项提交结果", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunBatchStartResultDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/teams": {
      "get": {
        "tags": ["快速运行"],
        "summary": "查询快速运行各用途的队伍选择与可选队伍",
        "operationId": "getQuickRunTeams",
        "responses": {
          "200": { "description": "队伍选择与可选队伍", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunTeamsDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      },
      "put": {
        "tags": ["快速运行"],
        "summary": "修改快速运行某一用途的队伍选择",
        "operationId": "updateQuickRunTeam",
        "requestBody": {
          "required": true,
          "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunTeamUpdateRequest" } } }
        },
        "responses": {
          "200": { "description": "修改后的队伍选择与可选队伍", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunTeamsDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/repository/sync": {
      "post": {
        "tags": ["快速运行"],
        "summary": "同步启用的远程脚本仓库并重建快速运行索引",
        "operationId": "syncQuickRunRepositories",
        "responses": {
          "200": { "description": "同步结果", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunRepositorySyncResultDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/runs/active": {
      "get": {
        "tags": ["快速运行"],
        "summary": "查询未结束的快速运行",
        "operationId": "getActiveQuickRuns",
        "responses": {
          "200": { "description": "运行说明数组，正在执行的在前", "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunRunDto" } } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/quick-run/runs/{runId}": {
      "get": {
        "tags": ["快速运行"],
        "summary": "查询一次快速运行的进度或结果",
        "operationId": "getQuickRun",
        "parameters": [
          { "name": "runId", "in": "path", "required": true, "schema": { "type": "string" } },
          { "name": "wait", "in": "query", "required": false, "description": "是否等待运行结束再返回", "schema": { "type": "boolean", "default": false } },
          { "name": "timeoutSeconds", "in": "query", "required": false, "description": "wait 为 true 时的最长等待秒数，默认 30，范围 1～300", "schema": { "type": "integer", "format": "int32", "default": 30 } }
        ],
        "responses": {
          "200": { "description": "运行说明", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunRunDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/quick-run/runs/{runId}/stop": {
      "post": {
        "tags": ["快速运行"],
        "summary": "停止或取消一次快速运行",
        "operationId": "stopQuickRun",
        "parameters": [
          { "name": "runId", "in": "path", "required": true, "schema": { "type": "string" } }
        ],
        "responses": {
          "200": { "description": "已请求停止的运行 ID", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiQuickRunStopResultDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/plans": {
      "get": {
        "tags": ["普通计划"],
        "summary": "列出全部可读取的普通计划",
        "operationId": "listPlans",
        "responses": {
          "200": { "description": "计划概要数组", "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/BgiPlanDto" } } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/plans/{planId}": {
      "get": {
        "tags": ["普通计划"],
        "summary": "读取一份计划的概要",
        "operationId": "getPlan",
        "parameters": [
          { "name": "planId", "in": "path", "required": true, "schema": { "type": "string" } }
        ],
        "responses": {
          "200": { "description": "计划概要", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiPlanDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/plans/{planId}/preview": {
      "post": {
        "tags": ["普通计划"],
        "summary": "按计划当前配置预测一次运行",
        "description": "只读：不入队、不写运行状态。请求体可省略，省略时预测整个计划。",
        "operationId": "previewPlan",
        "parameters": [
          { "name": "planId", "in": "path", "required": true, "schema": { "type": "string" } }
        ],
        "requestBody": {
          "required": false,
          "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiPlanPreviewRequest" } } }
        },
        "responses": {
          "200": { "description": "逐项预测结果", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiPlanPreviewDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/plans/{planId}/runs": {
      "post": {
        "tags": ["普通计划"],
        "summary": "提交一次计划运行",
        "description": "请求体可省略，省略时运行整个计划。",
        "operationId": "startPlan",
        "parameters": [
          { "name": "planId", "in": "path", "required": true, "schema": { "type": "string" } }
        ],
        "requestBody": {
          "required": false,
          "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiPlanRunRequest" } } }
        },
        "responses": {
          "200": { "description": "新提交的运行", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiPlanRunResultDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/runs/{runId}": {
      "get": {
        "tags": ["普通计划"],
        "summary": "查询一次计划运行的进度或结果",
        "operationId": "getPlanRun",
        "parameters": [
          { "name": "runId", "in": "path", "required": true, "schema": { "type": "string" } },
          { "name": "wait", "in": "query", "required": false, "description": "是否等待运行结束再返回", "schema": { "type": "boolean", "default": false } },
          { "name": "timeoutSeconds", "in": "query", "required": false, "description": "wait 为 true 时的最长等待秒数，默认 30，范围 1～300", "schema": { "type": "integer", "format": "int32", "default": 30 } }
        ],
        "responses": {
          "200": { "description": "运行状态与节点结果", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiTaskRunDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/runs/{runId}/stop": {
      "post": {
        "tags": ["普通计划"],
        "summary": "请求停止一次计划运行",
        "operationId": "stopPlanRun",
        "parameters": [
          { "name": "runId", "in": "path", "required": true, "schema": { "type": "string" } }
        ],
        "responses": {
          "200": { "description": "已请求停止的运行 ID", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiTaskRunStopResultDto" } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    },
    "/api/v1/triggers/status": {
      "get": {
        "tags": ["触发器"],
        "summary": "查询各启用触发器最近一次处理结果",
        "operationId": "getTriggerStatuses",
        "responses": {
          "200": { "description": "触发器处理结果数组", "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/BgiTaskTriggerStatusDto" } } } } },
          "401": { "$ref": "#/components/responses/Unauthorized" }
        }
      }
    },
    "/api/v1/plans/{planId}/triggers/{triggerId}/fire": {
      "post": {
        "tags": ["触发器"],
        "summary": "手动触发一次计划热键",
        "description": "只接受已启用的热键触发器，与在游戏里按下热键使用相同的准入和忙碌策略。",
        "operationId": "firePlanHotkey",
        "parameters": [
          { "name": "planId", "in": "path", "required": true, "schema": { "type": "string" } },
          { "name": "triggerId", "in": "path", "required": true, "schema": { "type": "string" } }
        ],
        "responses": {
          "200": { "description": "触发处理结果", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiPlanTriggerFireResultDto" } } } },
          "400": { "$ref": "#/components/responses/BadRequest" },
          "401": { "$ref": "#/components/responses/Unauthorized" },
          "404": { "$ref": "#/components/responses/NotFound" }
        }
      }
    }
  },
  "components": {
    "securitySchemes": {
      "bearerAuth": {
        "type": "http",
        "scheme": "bearer",
        "description": "Authorization: Bearer <访问令牌>；令牌在 BetterGI 外部访问设置页查看。"
      }
    },
    "responses": {
      "BadRequest": {
        "description": "请求不合法或无法按当前配置执行；code 常见为 invalid_request、quick_run_unavailable、quick_run_needs_confirm、quick_run_team_missing、repository_missing、trigger_not_hotkey、trigger_disabled",
        "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiErrorDto" } } }
      },
      "NotFound": {
        "description": "资源不存在；code 常见为 item_not_found、run_not_found、plan_not_found、trigger_not_found、not_found",
        "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiErrorDto" } } }
      },
      "Unauthorized": {
        "description": "缺少或无效的访问令牌；code 为 unauthorized",
        "content": { "application/json": { "schema": { "$ref": "#/components/schemas/BgiErrorDto" } } }
      }
    },
    "schemas": {
      "BgiErrorDto": {
        "type": "object",
        "required": ["code", "error"],
        "properties": {
          "code": { "type": "string", "description": "稳定的机器可读错误码" },
          "error": { "type": "string", "description": "可读的错误说明" }
        }
      },
      "BgiHealthDto": {
        "type": "object",
        "required": ["status", "instanceRole", "processId", "startedAtUtc", "uptimeSeconds"],
        "properties": {
          "status": { "type": "string" },
          "instanceRole": { "type": "string" },
          "processId": { "type": "integer", "format": "int32" },
          "startedAtUtc": { "type": "string", "format": "date-time" },
          "uptimeSeconds": { "type": "integer", "format": "int64" }
        }
      },
      "BgiVersionDto": {
        "type": "object",
        "required": ["product", "version", "apiVersion"],
        "properties": {
          "product": { "type": "string" },
          "version": { "type": "string" },
          "apiVersion": { "type": "string" }
        }
      },
      "BgiQuickRunRouteOptionDto": {
        "type": "object",
        "required": ["key", "name"],
        "properties": {
          "key": { "type": "string" },
          "name": { "type": "string" },
          "routeCount": { "type": "integer", "format": "int32" },
          "count": { "type": "integer", "format": "int32", "nullable": true }
        }
      },
      "BgiQuickRunItemDto": {
        "type": "object",
        "required": ["key", "kind", "name", "availability", "statusText"],
        "properties": {
          "key": { "type": "string" },
          "kind": { "type": "string" },
          "name": { "type": "string" },
          "source": { "type": "string" },
          "target": { "type": "string", "nullable": true },
          "isSupported": { "type": "boolean" },
          "isRoute": { "type": "boolean" },
          "isDomain": { "type": "boolean" },
          "availability": { "type": "string", "description": "Ready、NeedsConfirm、Unavailable、NeedsRepository 或 Open" },
          "statusText": { "type": "string" },
          "confirmText": { "type": "string", "nullable": true },
          "team": { "type": "string", "nullable": true },
          "routeOptions": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunRouteOptionDto" } }
        }
      },
      "BgiQuickRunSearchResultDto": {
        "type": "object",
        "properties": {
          "query": { "type": "string", "nullable": true },
          "category": { "type": "string", "nullable": true },
          "hasRepository": { "type": "boolean" },
          "items": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunItemDto" } }
        }
      },
      "BgiQuickRunTeamChoiceDto": {
        "type": "object",
        "properties": {
          "mode": { "type": "string", "nullable": true, "description": "Team、Current 或 Condition" },
          "teamId": { "type": "string", "nullable": true }
        }
      },
      "BgiQuickRunStartRequest": {
        "type": "object",
        "required": ["itemKey"],
        "properties": {
          "itemKey": { "type": "string" },
          "ignoresCooldown": { "type": "boolean" },
          "skipsCharacterRoutes": { "type": "boolean" },
          "confirm": { "type": "boolean" },
          "routeOption": { "type": "string", "nullable": true },
          "team": { "$ref": "#/components/schemas/BgiQuickRunTeamChoiceDto" },
          "parameters": { "type": "object", "nullable": true, "additionalProperties": true }
        }
      },
      "BgiQuickRunStartResultDto": {
        "type": "object",
        "required": ["runId", "itemKey", "name"],
        "properties": {
          "runId": { "type": "string" },
          "itemKey": { "type": "string" },
          "name": { "type": "string" }
        }
      },
      "BgiQuickRunBatchStartRequest": {
        "type": "object",
        "required": ["runs"],
        "properties": {
          "runs": { "type": "array", "maxItems": 50, "items": { "$ref": "#/components/schemas/BgiQuickRunStartRequest" } }
        }
      },
      "BgiQuickRunBatchItemResultDto": {
        "type": "object",
        "properties": {
          "index": { "type": "integer", "format": "int32" },
          "itemKey": { "type": "string" },
          "ok": { "type": "boolean" },
          "runId": { "type": "string", "nullable": true },
          "name": { "type": "string", "nullable": true },
          "code": { "type": "string", "nullable": true },
          "error": { "type": "string", "nullable": true }
        }
      },
      "BgiQuickRunBatchStartResultDto": {
        "type": "object",
        "properties": {
          "total": { "type": "integer", "format": "int32" },
          "succeeded": { "type": "integer", "format": "int32" },
          "failed": { "type": "integer", "format": "int32" },
          "results": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunBatchItemResultDto" } }
        }
      },
      "BgiQuickRunTeamStateDto": {
        "type": "object",
        "required": ["text"],
        "properties": {
          "mode": { "type": "string", "nullable": true },
          "teamId": { "type": "string", "nullable": true },
          "text": { "type": "string" }
        }
      },
      "BgiQuickRunCombatTeamDto": {
        "type": "object",
        "required": ["id", "name", "partyName"],
        "properties": {
          "id": { "type": "string" },
          "name": { "type": "string" },
          "partyName": { "type": "string" },
          "isDefault": { "type": "boolean" }
        }
      },
      "BgiQuickRunCharacterTeamDto": {
        "type": "object",
        "required": ["need", "name", "team"],
        "properties": {
          "need": { "type": "string" },
          "name": { "type": "string" },
          "team": { "$ref": "#/components/schemas/BgiQuickRunTeamStateDto" }
        }
      },
      "BgiQuickRunTeamsDto": {
        "type": "object",
        "required": ["defaultTeamId", "combat", "routeCombat", "collect"],
        "properties": {
          "hasPartyConditions": { "type": "boolean" },
          "defaultTeamId": { "type": "string" },
          "teams": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunCombatTeamDto" } },
          "isCombatReady": { "type": "boolean" },
          "combat": { "$ref": "#/components/schemas/BgiQuickRunTeamStateDto" },
          "routeCombat": { "$ref": "#/components/schemas/BgiQuickRunTeamStateDto" },
          "collect": { "$ref": "#/components/schemas/BgiQuickRunTeamStateDto" },
          "characters": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunCharacterTeamDto" } }
        }
      },
      "BgiQuickRunTeamUpdateRequest": {
        "type": "object",
        "required": ["purpose"],
        "properties": {
          "purpose": { "type": "string", "description": "Combat、RouteCombat、Collect 或 Characters" },
          "character": { "type": "string", "nullable": true },
          "mode": { "type": "string", "nullable": true, "description": "Team、Current 或 Condition；留空表示清除选择" },
          "teamId": { "type": "string", "nullable": true },
          "partyName": { "type": "string", "nullable": true }
        }
      },
      "BgiQuickRunRepositoryFailureDto": {
        "type": "object",
        "properties": {
          "id": { "type": "string" },
          "name": { "type": "string" },
          "message": { "type": "string" }
        }
      },
      "BgiQuickRunRepositorySyncResultDto": {
        "type": "object",
        "properties": {
          "total": { "type": "integer", "format": "int32" },
          "updated": { "type": "integer", "format": "int32" },
          "failures": { "type": "array", "items": { "$ref": "#/components/schemas/BgiQuickRunRepositoryFailureDto" } },
          "hasRepository": { "type": "boolean" }
        }
      },
      "BgiQuickRunRunDto": {
        "type": "object",
        "required": ["runId", "name", "state", "detail"],
        "properties": {
          "runId": { "type": "string" },
          "itemKey": { "type": "string", "nullable": true },
          "name": { "type": "string" },
          "state": { "type": "string", "description": "Queued、Running、Stopping、Completed、TeamProblem、Failed 或 Stopped" },
          "detail": { "type": "string" },
          "finished": { "type": "integer", "format": "int32" },
          "total": { "type": "integer", "format": "int32" },
          "isActive": { "type": "boolean" }
        }
      },
      "BgiQuickRunStopResultDto": {
        "type": "object",
        "required": ["runId"],
        "properties": {
          "runId": { "type": "string" }
        }
      },
      "BgiPlanTriggerDto": {
        "type": "object",
        "required": ["id", "kind", "displayText"],
        "properties": {
          "id": { "type": "string" },
          "kind": { "type": "string", "description": "Schedule 或 Hotkey" },
          "enabled": { "type": "boolean" },
          "displayText": { "type": "string" },
          "cron": { "type": "string", "nullable": true },
          "hotkey": { "type": "string", "nullable": true },
          "targetTaskId": { "type": "string", "nullable": true }
        }
      },
      "BgiPlanDto": {
        "type": "object",
        "required": ["id", "name", "purpose"],
        "properties": {
          "id": { "type": "string" },
          "name": { "type": "string" },
          "description": { "type": "string", "nullable": true },
          "purpose": { "type": "string", "description": "General 或 OneDragon" },
          "revision": { "type": "integer", "format": "int64" },
          "accountId": { "type": "string", "nullable": true },
          "combatTeamId": { "type": "string", "nullable": true },
          "taskCount": { "type": "integer", "format": "int32" },
          "triggers": { "type": "array", "items": { "$ref": "#/components/schemas/BgiPlanTriggerDto" } }
        }
      },
      "BgiPlanPreviewRequest": {
        "type": "object",
        "properties": {
          "targetTaskId": { "type": "string", "nullable": true },
          "startTaskAddress": { "type": "string", "nullable": true },
          "accountId": { "type": "string", "nullable": true }
        }
      },
      "BgiPlanPreviewItemDto": {
        "type": "object",
        "required": ["taskAddress", "name", "taskType", "outcome"],
        "properties": {
          "taskAddress": { "type": "string" },
          "name": { "type": "string" },
          "taskType": { "type": "string" },
          "outcome": { "type": "string", "description": "Execute、Disabled、CoolingDown、Completed 或 RepeatedInRun" },
          "repeatedTaskName": { "type": "string", "nullable": true }
        }
      },
      "BgiPlanPreviewDto": {
        "type": "object",
        "required": ["planName", "accountId", "accountName"],
        "properties": {
          "planName": { "type": "string" },
          "accountId": { "type": "string" },
          "accountName": { "type": "string" },
          "accountNotice": { "type": "string", "nullable": true },
          "serverUtcOffsetMinutes": { "type": "integer", "format": "int32" },
          "preparedAt": { "type": "string", "format": "date-time" },
          "executeCount": { "type": "integer", "format": "int32" },
          "cooldownSkipCount": { "type": "integer", "format": "int32" },
          "unmatchedCount": { "type": "integer", "format": "int32" },
          "items": { "type": "array", "items": { "$ref": "#/components/schemas/BgiPlanPreviewItemDto" } }
        }
      },
      "BgiPlanRunRequest": {
        "type": "object",
        "properties": {
          "targetTaskId": { "type": "string", "nullable": true },
          "startTaskAddress": { "type": "string", "nullable": true }
        }
      },
      "BgiPlanRunResultDto": {
        "type": "object",
        "required": ["runId", "planId", "name"],
        "properties": {
          "runId": { "type": "string" },
          "planId": { "type": "string" },
          "name": { "type": "string" }
        }
      },
      "BgiTaskNodeResultDto": {
        "type": "object",
        "required": ["taskAddress", "taskName", "taskType", "status", "message"],
        "properties": {
          "taskAddress": { "type": "string" },
          "taskName": { "type": "string" },
          "taskType": { "type": "string" },
          "attempt": { "type": "integer", "format": "int32" },
          "status": { "type": "string", "description": "Skipped、Succeeded、Failed、Cancelled 或 NeedsAttention" },
          "message": { "type": "string" },
          "startedAt": { "type": "string", "format": "date-time" },
          "finishedAt": { "type": "string", "format": "date-time" }
        }
      },
      "BgiTaskRunDto": {
        "type": "object",
        "required": ["runId", "planId", "planName", "source", "state", "message"],
        "properties": {
          "runId": { "type": "string" },
          "planId": { "type": "string" },
          "planName": { "type": "string" },
          "source": { "type": "string" },
          "triggerId": { "type": "string", "nullable": true },
          "targetTaskId": { "type": "string", "nullable": true },
          "startTaskAddress": { "type": "string", "nullable": true },
          "state": { "type": "string", "description": "Queued、Running、Cancelling、Succeeded、Failed、Cancelled、Interrupted、NeedsAttention 或 Expired" },
          "isActive": { "type": "boolean" },
          "message": { "type": "string" },
          "currentTaskAddress": { "type": "string", "nullable": true },
          "accountId": { "type": "string", "nullable": true },
          "submittedAt": { "type": "string", "format": "date-time" },
          "startedAt": { "type": "string", "format": "date-time", "nullable": true },
          "finishedAt": { "type": "string", "format": "date-time", "nullable": true },
          "nodes": { "type": "array", "items": { "$ref": "#/components/schemas/BgiTaskNodeResultDto" } }
        }
      },
      "BgiTaskRunStopResultDto": {
        "type": "object",
        "required": ["runId"],
        "properties": {
          "runId": { "type": "string" }
        }
      },
      "BgiTaskTriggerStatusDto": {
        "type": "object",
        "required": ["planId", "triggerId", "outcome"],
        "properties": {
          "planId": { "type": "string" },
          "triggerId": { "type": "string" },
          "triggerActivatedAtUtc": { "type": "string", "format": "date-time" },
          "outcome": { "type": "string", "description": "Waiting、Submitted、Missed、Merged 或 PrepareFailed" },
          "message": { "type": "string" },
          "runId": { "type": "string", "nullable": true },
          "runStatus": { "type": "string", "nullable": true },
          "nextOccurrenceUtc": { "type": "string", "format": "date-time", "nullable": true }
        }
      },
      "BgiPlanTriggerFireResultDto": {
        "type": "object",
        "required": ["planId", "triggerId"],
        "properties": {
          "planId": { "type": "string" },
          "triggerId": { "type": "string" },
          "outcome": { "type": "string", "nullable": true },
          "message": { "type": "string", "nullable": true },
          "runId": { "type": "string", "nullable": true }
        }
      }
    }
  }
}
""";
}
