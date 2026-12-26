/**
 * AUTO-GENERATED. Do not edit by hand.
 *
 * Regenerate with: npm run api:types
 * Source: backend Swagger (Swashbuckle.AspNetCore) at /swagger/v1/swagger.json
 */
export interface paths {
    "/api/Admin/backup": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Admin/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        /** Format: binary */
                        backupFile?: string;
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Admin/discord/weekly-report": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    dryRun?: boolean;
                    force?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/AiProviders": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AiProviderInfoDto"][];
                        "application/json": components["schemas"]["AiProviderInfoDto"][];
                        "text/json": components["schemas"]["AiProviderInfoDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/AiProviders/prompt-defaults": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AiPromptDefaultsDto"];
                        "application/json": components["schemas"]["AiPromptDefaultsDto"];
                        "text/json": components["schemas"]["AiPromptDefaultsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/AiProviders/{provider}/test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    provider: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AiProviderTestResultDto"];
                        "application/json": components["schemas"]["AiProviderTestResultDto"];
                        "text/json": components["schemas"]["AiProviderTestResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/AiProviders/{provider}/models": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    provider: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AiProviderModelsDto"];
                        "application/json": components["schemas"]["AiProviderModelsDto"];
                        "text/json": components["schemas"]["AiProviderModelsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/media/audio-lessons/{textId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        patch?: never;
        trace?: never;
    };
    "/api/media/audiobooks/{bookId}/{trackId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                    trackId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                    trackId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        patch?: never;
        trace?: never;
    };
    "/api/Auth/login": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["LoginRequest"];
                    "text/json": components["schemas"]["LoginRequest"];
                    "application/*+json": components["schemas"]["LoginRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Auth/logout": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Auth/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AccountStatus"];
                        "application/json": components["schemas"]["AccountStatus"];
                        "text/json": components["schemas"]["AccountStatus"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Auth/setup": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SetupRequest"];
                    "text/json": components["schemas"]["SetupRequest"];
                    "application/*+json": components["schemas"]["SetupRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Auth/change-password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["ChangePasswordRequest"];
                    "text/json": components["schemas"]["ChangePasswordRequest"];
                    "application/*+json": components["schemas"]["ChangePasswordRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Auth/mpv-token": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Auth/mpv-token/revoke": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/bookmarks/{textId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextBookmarksDto"];
                        "application/json": components["schemas"]["TextBookmarksDto"];
                        "text/json": components["schemas"]["TextBookmarksDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/bookmarks/{textId}/{sentenceIndex}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                    sentenceIndex: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SetBookmarkRequest"];
                    "text/json": components["schemas"]["SetBookmarkRequest"];
                    "application/*+json": components["schemas"]["SetBookmarkRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextBookmarksDto"];
                        "application/json": components["schemas"]["TextBookmarksDto"];
                        "text/json": components["schemas"]["TextBookmarksDto"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/bookmarks/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["ImportBookmarksRequest"];
                    "text/json": components["schemas"]["ImportBookmarksRequest"];
                    "application/*+json": components["schemas"]["ImportBookmarksRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ImportBookmarksResult"];
                        "application/json": components["schemas"]["ImportBookmarksResult"];
                        "text/json": components["schemas"]["ImportBookmarksResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["BookDto"][];
                        "application/json": components["schemas"]["BookDto"][];
                        "text/json": components["schemas"]["BookDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateBookDto"];
                    "text/json": components["schemas"]["CreateBookDto"];
                    "application/*+json": components["schemas"]["CreateBookDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["BookDto"];
                        "application/json": components["schemas"]["BookDto"];
                        "text/json": components["schemas"]["BookDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["BookDetailDto"];
                        "application/json": components["schemas"]["BookDetailDto"];
                        "text/json": components["schemas"]["BookDetailDto"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateBookDto"];
                    "text/json": components["schemas"]["UpdateBookDto"];
                    "application/*+json": components["schemas"]["UpdateBookDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/upload": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        /** Format: int32 */
                        LanguageId: number;
                        Tags?: string[];
                        /** Format: binary */
                        File: string;
                        SegmentationProfile?: string;
                        TitleOverride?: string;
                        SplitMethod: string;
                        /** Format: int32 */
                        MaxSegmentSize: number;
                        SubSplitOversized?: boolean;
                        ChapterTitles?: string[];
                        ChapterGroupingsJson?: string;
                        /** Format: int32 */
                        FolderId?: number;
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["BookDto"];
                        "application/json": components["schemas"]["BookDto"];
                        "text/json": components["schemas"]["BookDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/preview-split": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        /** Format: int32 */
                        LanguageId: number;
                        Tags?: string[];
                        /** Format: binary */
                        File: string;
                        SegmentationProfile?: string;
                        TitleOverride?: string;
                        SplitMethod: string;
                        /** Format: int32 */
                        MaxSegmentSize: number;
                        SubSplitOversized?: boolean;
                        ChapterTitles?: string[];
                        ChapterGroupingsJson?: string;
                        /** Format: int32 */
                        FolderId?: number;
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SplitPreviewDto"];
                        "application/json": components["schemas"]["SplitPreviewDto"];
                        "text/json": components["schemas"]["SplitPreviewDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/preview-split-manual": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateBookDto"];
                    "text/json": components["schemas"]["CreateBookDto"];
                    "application/*+json": components["schemas"]["CreateBookDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SplitPreviewDto"];
                        "application/json": components["schemas"]["SplitPreviewDto"];
                        "text/json": components["schemas"]["SplitPreviewDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/preview-re-split": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["ReSplitRequestDto"];
                    "text/json": components["schemas"]["ReSplitRequestDto"];
                    "application/*+json": components["schemas"]["ReSplitRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SplitPreviewDto"];
                        "application/json": components["schemas"]["SplitPreviewDto"];
                        "text/json": components["schemas"]["SplitPreviewDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/re-split": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["ReSplitRequestDto"];
                    "text/json": components["schemas"]["ReSplitRequestDto"];
                    "application/*+json": components["schemas"]["ReSplitRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{bookId}/audiobook": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        Files: string[];
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/lastread": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateLastReadDto"];
                    "text/json": components["schemas"]["UpdateLastReadDto"];
                    "application/*+json": components["schemas"]["UpdateLastReadDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/complete-lesson": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CompleteLessonDto"];
                    "text/json": components["schemas"]["CompleteLessonDto"];
                    "application/*+json": components["schemas"]["CompleteLessonDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["BookStatsDto"];
                        "application/json": components["schemas"]["BookStatsDto"];
                        "text/json": components["schemas"]["BookStatsDto"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/finish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["FinishBookRequest"];
                    "text/json": components["schemas"]["FinishBookRequest"];
                    "application/*+json": components["schemas"]["FinishBookRequest"];
                };
            };
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/undo-finish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UndoBookFinishRequest"];
                    "text/json": components["schemas"]["UndoBookFinishRequest"];
                    "application/*+json": components["schemas"]["UndoBookFinishRequest"];
                };
            };
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/reread": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": string;
                        "application/json": string;
                        "text/json": string;
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Books/{id}/next-lesson": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    currentTextId?: number;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NextLessonDto"];
                        "application/json": components["schemas"]["NextLessonDto"];
                        "text/json": components["schemas"]["NextLessonDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/segmentation/jieba-v1/dictionary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/DataManagement/backup": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/DataManagement/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        /** Format: binary */
                        backupFile?: string;
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["FolderDto"][];
                        "application/json": components["schemas"]["FolderDto"][];
                        "text/json": components["schemas"]["FolderDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateFolderDto"];
                    "text/json": components["schemas"]["CreateFolderDto"];
                    "application/*+json": components["schemas"]["CreateFolderDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["FolderDto"];
                        "application/json": components["schemas"]["FolderDto"];
                        "text/json": components["schemas"]["FolderDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders/library": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    folderId?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LibraryContentsDto"];
                        "application/json": components["schemas"]["LibraryContentsDto"];
                        "text/json": components["schemas"]["LibraryContentsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders/search": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    q?: string;
                    excludeFolderId?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LibrarySearchResultDto"];
                        "application/json": components["schemas"]["LibrarySearchResultDto"];
                        "text/json": components["schemas"]["LibrarySearchResultDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateFolderDto"];
                    "text/json": components["schemas"]["UpdateFolderDto"];
                    "application/*+json": components["schemas"]["UpdateFolderDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders/delete-items": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: {
            parameters: {
                query?: {
                    textIds?: string;
                    bookIds?: string;
                    folderIds?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders/move-items": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["MoveItemsDto"];
                    "text/json": components["schemas"]["MoveItemsDto"];
                    "application/*+json": components["schemas"]["MoveItemsDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Folders/reorder": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["ReorderItemsDto"];
                    "text/json": components["schemas"]["ReorderItemsDto"];
                    "application/*+json": components["schemas"]["ReorderItemsDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Goals": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    status?: string;
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["GoalProgressDto"][];
                        "application/json": components["schemas"]["GoalProgressDto"][];
                        "text/json": components["schemas"]["GoalProgressDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateGoalDto"];
                    "text/json": components["schemas"]["CreateGoalDto"];
                    "application/*+json": components["schemas"]["CreateGoalDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["GoalProgressDto"];
                        "application/json": components["schemas"]["GoalProgressDto"];
                        "text/json": components["schemas"]["GoalProgressDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Goals/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["GoalProgressDto"];
                        "application/json": components["schemas"]["GoalProgressDto"];
                        "text/json": components["schemas"]["GoalProgressDto"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateGoalDto"];
                    "text/json": components["schemas"]["UpdateGoalDto"];
                    "application/*+json": components["schemas"]["UpdateGoalDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["GoalProgressDto"];
                        "application/json": components["schemas"]["GoalProgressDto"];
                        "text/json": components["schemas"]["GoalProgressDto"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Goals/{id}/archive": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Goals/{id}/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Goals/suggestions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    type?: components["schemas"]["GoalType"];
                    languageId?: number;
                    recurrence?: components["schemas"]["GoalRecurrence"];
                    mode?: components["schemas"]["GoalMode"];
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["GoalSuggestionDto"];
                        "application/json": components["schemas"]["GoalSuggestionDto"];
                        "text/json": components["schemas"]["GoalSuggestionDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Hardcover/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["HardcoverConnectionResult"];
                        "application/json": components["schemas"]["HardcoverConnectionResult"];
                        "text/json": components["schemas"]["HardcoverConnectionResult"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Hardcover/match/{bookId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["HardcoverMatchRequest"];
                    "text/json": components["schemas"]["HardcoverMatchRequest"];
                    "application/*+json": components["schemas"]["HardcoverMatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["HardcoverMatchResult"];
                        "application/json": components["schemas"]["HardcoverMatchResult"];
                        "text/json": components["schemas"]["HardcoverMatchResult"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Bad Gateway */
                502: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Hardcover/link/{bookId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Hardcover/import-metadata/{bookId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["HardcoverMetadataImportResult"];
                        "application/json": components["schemas"]["HardcoverMetadataImportResult"];
                        "text/json": components["schemas"]["HardcoverMetadataImportResult"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Bad Gateway */
                502: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Hardcover/sync-progress/{bookId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["HardcoverProgressSyncResult"];
                        "application/json": components["schemas"]["HardcoverProgressSyncResult"];
                        "text/json": components["schemas"]["HardcoverProgressSyncResult"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Bad Gateway */
                502: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Hardcover/sync-all": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["HardcoverSyncAllResult"];
                        "application/json": components["schemas"]["HardcoverSyncAllResult"];
                        "text/json": components["schemas"]["HardcoverSyncAllResult"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProblemDetails"];
                        "application/json": components["schemas"]["ProblemDetails"];
                        "text/json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Bad Gateway */
                502: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Health/ready": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        patch?: never;
        trace?: never;
    };
    "/api/Health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        patch?: never;
        trace?: never;
    };
    "/api/Languages": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["Language"][];
                        "application/json": components["schemas"]["Language"][];
                        "text/json": components["schemas"]["Language"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["Language"];
                    "text/json": components["schemas"]["Language"];
                    "application/*+json": components["schemas"]["Language"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["Language"];
                        "application/json": components["schemas"]["Language"];
                        "text/json": components["schemas"]["Language"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Languages/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["Language"];
                        "application/json": components["schemas"]["Language"];
                        "text/json": components["schemas"]["Language"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["Language"];
                    "text/json": components["schemas"]["Language"];
                    "application/*+json": components["schemas"]["Language"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Languages/{id}/reset-content": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/legacy-backup-import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/legacy-backup-import/commit": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["LegacyBackupCommitRequest"];
                    "text/json": components["schemas"]["LegacyBackupCommitRequest"];
                    "application/*+json": components["schemas"]["LegacyBackupCommitRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/legacy-backup-import/jobs/{jobId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    jobId: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/lesson-study/{textId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LessonStudyDto"];
                        "application/json": components["schemas"]["LessonStudyDto"];
                        "text/json": components["schemas"]["LessonStudyDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/lesson-study/{textId}/count": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SetLessonStudyCountRequest"];
                    "text/json": components["schemas"]["SetLessonStudyCountRequest"];
                    "application/*+json": components["schemas"]["SetLessonStudyCountRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/lesson-study/{textId}/listen": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["LogLessonListenRequest"];
                    "text/json": components["schemas"]["LogLessonListenRequest"];
                    "application/*+json": components["schemas"]["LogLessonListenRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/mpv/languages": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["MpvLanguagesResponseDto"];
                        "application/json": components["schemas"]["MpvLanguagesResponseDto"];
                        "text/json": components["schemas"]["MpvLanguagesResponseDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/mpv/session": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["MpvSessionRequestDto"];
                    "text/json": components["schemas"]["MpvSessionRequestDto"];
                    "application/*+json": components["schemas"]["MpvSessionRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["MpvSessionResponseDto"];
                        "application/json": components["schemas"]["MpvSessionResponseDto"];
                        "text/json": components["schemas"]["MpvSessionResponseDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/mpv/auto-translate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["MpvAutoTranslateRequestDto"];
                    "text/json": components["schemas"]["MpvAutoTranslateRequestDto"];
                    "application/*+json": components["schemas"]["MpvAutoTranslateRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["MpvAutoTranslateResponseDto"];
                        "application/json": components["schemas"]["MpvAutoTranslateResponseDto"];
                        "text/json": components["schemas"]["MpvAutoTranslateResponseDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/mpv/lookup": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["MpvLookupRequestDto"];
                    "text/json": components["schemas"]["MpvLookupRequestDto"];
                    "application/*+json": components["schemas"]["MpvLookupRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["MpvLookupResponseDto"];
                        "application/json": components["schemas"]["MpvLookupResponseDto"];
                        "text/json": components["schemas"]["MpvLookupResponseDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/NewsFeeds": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NewsFeedDto"][];
                        "application/json": components["schemas"]["NewsFeedDto"][];
                        "text/json": components["schemas"]["NewsFeedDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AddNewsFeedDto"];
                    "text/json": components["schemas"]["AddNewsFeedDto"];
                    "application/*+json": components["schemas"]["AddNewsFeedDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NewsFeedDto"];
                        "application/json": components["schemas"]["NewsFeedDto"];
                        "text/json": components["schemas"]["NewsFeedDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/NewsFeeds/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateNewsFeedDto"];
                    "text/json": components["schemas"]["UpdateNewsFeedDto"];
                    "application/*+json": components["schemas"]["UpdateNewsFeedDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NewsFeedDto"];
                        "application/json": components["schemas"]["NewsFeedDto"];
                        "text/json": components["schemas"]["NewsFeedDto"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/NewsFeeds/{id}/fetch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NewsFeedFetchResultDto"];
                        "application/json": components["schemas"]["NewsFeedFetchResultDto"];
                        "text/json": components["schemas"]["NewsFeedFetchResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/NewsFeeds/{id}/entries": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NewsFeedEntriesDto"];
                        "application/json": components["schemas"]["NewsFeedEntriesDto"];
                        "text/json": components["schemas"]["NewsFeedEntriesDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/NewsFeeds/{id}/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["ImportNewsEntriesDto"];
                    "text/json": components["schemas"]["ImportNewsEntriesDto"];
                    "application/*+json": components["schemas"]["ImportNewsEntriesDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["NewsFeedFetchResultDto"];
                        "application/json": components["schemas"]["NewsFeedFetchResultDto"];
                        "text/json": components["schemas"]["NewsFeedFetchResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/bootstrap": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountBootstrapRequest"];
                    "text/json": components["schemas"]["AccountBootstrapRequest"];
                    "application/*+json": components["schemas"]["AccountBootstrapRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/enroll": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountGrantRequest"];
                    "text/json": components["schemas"]["AccountGrantRequest"];
                    "application/*+json": components["schemas"]["AccountGrantRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/resend": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountGrantRequest"];
                    "text/json": components["schemas"]["AccountGrantRequest"];
                    "application/*+json": components["schemas"]["AccountGrantRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountGrantPasswordRequest"];
                    "text/json": components["schemas"]["AccountGrantPasswordRequest"];
                    "application/*+json": components["schemas"]["AccountGrantPasswordRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountGrantPreviewRequest"];
                    "text/json": components["schemas"]["AccountGrantPreviewRequest"];
                    "application/*+json": components["schemas"]["AccountGrantPreviewRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AccountGrantPreview"];
                        "application/json": components["schemas"]["AccountGrantPreview"];
                        "text/json": components["schemas"]["AccountGrantPreview"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/forgot-password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountEmailRequest"];
                    "text/json": components["schemas"]["AccountEmailRequest"];
                    "application/*+json": components["schemas"]["AccountEmailRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/reset-password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountGrantPasswordRequest"];
                    "text/json": components["schemas"]["AccountGrantPasswordRequest"];
                    "application/*+json": components["schemas"]["AccountGrantPasswordRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/change-email": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountChangeEmailRequest"];
                    "text/json": components["schemas"]["AccountChangeEmailRequest"];
                    "application/*+json": components["schemas"]["AccountChangeEmailRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/online/verify-email": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountGrantRequest"];
                    "text/json": components["schemas"]["AccountGrantRequest"];
                    "application/*+json": components["schemas"]["AccountGrantRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/learners": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LearnerAccount"][];
                        "application/json": components["schemas"]["LearnerAccount"][];
                        "text/json": components["schemas"]["LearnerAccount"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/invites": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LearnerInvitation"][];
                        "application/json": components["schemas"]["LearnerInvitation"][];
                        "text/json": components["schemas"]["LearnerInvitation"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountEmailRequest"];
                    "text/json": components["schemas"]["AccountEmailRequest"];
                    "application/*+json": components["schemas"]["AccountEmailRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LearnerInvitation"];
                        "application/json": components["schemas"]["LearnerInvitation"];
                        "text/json": components["schemas"]["LearnerInvitation"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/invites/{id}/reissue": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LearnerInvitation"];
                        "application/json": components["schemas"]["LearnerInvitation"];
                        "text/json": components["schemas"]["LearnerInvitation"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/invites/{id}/cancel": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/learners/{id}/suspend": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/learners/{id}/reinstate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/accounts/controls": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AccountControls"];
                        "application/json": components["schemas"]["AccountControls"];
                        "text/json": components["schemas"]["AccountControls"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AccountControls"];
                    "text/json": components["schemas"]["AccountControls"];
                    "application/*+json": components["schemas"]["AccountControls"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AccountControls"];
                        "application/json": components["schemas"]["AccountControls"];
                        "text/json": components["schemas"]["AccountControls"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/personal-backup": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/personal-backup/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/personal-backup/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["PersonalBackupRestoreRequest"];
                    "text/json": components["schemas"]["PersonalBackupRestoreRequest"];
                    "application/*+json": components["schemas"]["PersonalBackupRestoreRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/profiles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProfileSummary"][];
                        "application/json": components["schemas"]["ProfileSummary"][];
                        "text/json": components["schemas"]["ProfileSummary"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateProfileRequest"];
                    "text/json": components["schemas"]["CreateProfileRequest"];
                    "application/*+json": components["schemas"]["CreateProfileRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProfileSummary"];
                        "application/json": components["schemas"]["ProfileSummary"];
                        "text/json": components["schemas"]["ProfileSummary"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/profiles/select": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SelectProfileRequest"];
                    "text/json": components["schemas"]["SelectProfileRequest"];
                    "application/*+json": components["schemas"]["SelectProfileRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AccountStatus"];
                        "application/json": components["schemas"]["AccountStatus"];
                        "text/json": components["schemas"]["AccountStatus"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/profiles/me": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["RenameProfileRequest"];
                    "text/json": components["schemas"]["RenameProfileRequest"];
                    "application/*+json": components["schemas"]["RenameProfileRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ProfileSummary"];
                        "application/json": components["schemas"]["ProfileSummary"];
                        "text/json": components["schemas"]["ProfileSummary"];
                    };
                };
            };
        };
        trace?: never;
    };
    "/api/SentenceTranslation": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SentenceTranslationRequest"];
                    "text/json": components["schemas"]["SentenceTranslationRequest"];
                    "application/*+json": components["schemas"]["SentenceTranslationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SentenceTranslationResponse"];
                        "application/json": components["schemas"]["SentenceTranslationResponse"];
                        "text/json": components["schemas"]["SentenceTranslationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/SentenceTranslation/full-text": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SentenceTranslationRequest"];
                    "text/json": components["schemas"]["SentenceTranslationRequest"];
                    "application/*+json": components["schemas"]["SentenceTranslationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SentenceTranslationResponse"];
                        "application/json": components["schemas"]["SentenceTranslationResponse"];
                        "text/json": components["schemas"]["SentenceTranslationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/SentenceTranslation/explain": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SentenceTranslationRequest"];
                    "text/json": components["schemas"]["SentenceTranslationRequest"];
                    "application/*+json": components["schemas"]["SentenceTranslationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SentenceExplanationResponse"];
                        "application/json": components["schemas"]["SentenceExplanationResponse"];
                        "text/json": components["schemas"]["SentenceExplanationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/SentenceTranslation/selection": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SelectionTranslationRequest"];
                    "text/json": components["schemas"]["SelectionTranslationRequest"];
                    "application/*+json": components["schemas"]["SelectionTranslationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SelectionTranslationResponse"];
                        "application/json": components["schemas"]["SelectionTranslationResponse"];
                        "text/json": components["schemas"]["SelectionTranslationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/examples": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    includeTexts?: boolean;
                };
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardExampleOptionsDto"];
                        "application/json": components["schemas"]["SrsCardExampleOptionsDto"];
                        "text/json": components["schemas"]["SrsCardExampleOptionsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/examples/generate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsCardExampleGenerationDto"];
                    "text/json": components["schemas"]["SrsCardExampleGenerationDto"];
                    "application/*+json": components["schemas"]["SrsCardExampleGenerationDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsExampleSuggestionDto"][];
                        "application/json": components["schemas"]["SrsExampleSuggestionDto"][];
                        "text/json": components["schemas"]["SrsExampleSuggestionDto"][];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/translations/generate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsCardTranslationGenerationDto"];
                    "text/json": components["schemas"]["SrsCardTranslationGenerationDto"];
                    "application/*+json": components["schemas"]["SrsCardTranslationGenerationDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": string[];
                        "application/json": string[];
                        "text/json": string[];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsCardPreviewRequestDto"];
                    "text/json": components["schemas"]["SrsCardPreviewRequestDto"];
                    "application/*+json": components["schemas"]["SrsCardPreviewRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardPreviewDto"];
                        "application/json": components["schemas"]["SrsCardPreviewDto"];
                        "text/json": components["schemas"]["SrsCardPreviewDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/content": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsCardContentUpdateDto"];
                    "text/json": components["schemas"]["SrsCardContentUpdateDto"];
                    "application/*+json": components["schemas"]["SrsCardContentUpdateDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardContentDto"];
                        "application/json": components["schemas"]["SrsCardContentDto"];
                        "text/json": components["schemas"]["SrsCardContentDto"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/settings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDeckSettingsDto"];
                        "application/json": components["schemas"]["SrsDeckSettingsDto"];
                        "text/json": components["schemas"]["SrsDeckSettingsDto"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsDeckSettingsUpdateDto"];
                    "text/json": components["schemas"]["SrsDeckSettingsUpdateDto"];
                    "application/*+json": components["schemas"]["SrsDeckSettingsUpdateDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDeckSettingsDto"];
                        "application/json": components["schemas"]["SrsDeckSettingsDto"];
                        "text/json": components["schemas"]["SrsDeckSettingsDto"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/due": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                    status?: string;
                    onlyOneTarget?: boolean;
                    flag?: number;
                    tags?: string;
                    limit?: number;
                    timezoneOffsetMinutes?: number;
                    deckId?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDueCardDto"][];
                        "application/json": components["schemas"]["SrsDueCardDto"][];
                        "text/json": components["schemas"]["SrsDueCardDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/review": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsReviewSubmitDto"];
                    "text/json": components["schemas"]["SrsReviewSubmitDto"];
                    "application/*+json": components["schemas"]["SrsReviewSubmitDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsReviewResultDto"];
                        "application/json": components["schemas"]["SrsReviewResultDto"];
                        "text/json": components["schemas"]["SrsReviewResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/mine": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsMineDto"];
                    "text/json": components["schemas"]["SrsMineDto"];
                    "application/*+json": components["schemas"]["SrsMineDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/last-review": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsReviewLogDto"];
                        "application/json": components["schemas"]["SrsReviewLogDto"];
                        "text/json": components["schemas"]["SrsReviewLogDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/undo": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsUndoDto"];
                    "text/json": components["schemas"]["SrsUndoDto"];
                    "application/*+json": components["schemas"]["SrsUndoDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/forecast": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                    days?: number;
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsForecastDto"][];
                        "application/json": components["schemas"]["SrsForecastDto"][];
                        "text/json": components["schemas"]["SrsForecastDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/phrases/{wordId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    wordId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsPhraseDto"][];
                        "application/json": components["schemas"]["SrsPhraseDto"][];
                        "text/json": components["schemas"]["SrsPhraseDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/phrases/{phraseId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    phraseId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/stats": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsStatsDto"];
                        "application/json": components["schemas"]["SrsStatsDto"];
                        "text/json": components["schemas"]["SrsStatsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/suspend/{cardId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsSuspendRequestDto"];
                    "text/json": components["schemas"]["SrsSuspendRequestDto"];
                    "application/*+json": components["schemas"]["SrsSuspendRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsSuspendResultDto"];
                        "application/json": components["schemas"]["SrsSuspendResultDto"];
                        "text/json": components["schemas"]["SrsSuspendResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/unsuspend/{cardId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/suspended": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsSuspendedCardDto"][];
                        "application/json": components["schemas"]["SrsSuspendedCardDto"][];
                        "text/json": components["schemas"]["SrsSuspendedCardDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/bury/{cardId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsCardPatchDto"];
                    "text/json": components["schemas"]["SrsCardPatchDto"];
                    "application/*+json": components["schemas"]["SrsCardPatchDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardPatchResultDto"];
                        "application/json": components["schemas"]["SrsCardPatchResultDto"];
                        "text/json": components["schemas"]["SrsCardPatchResultDto"];
                    };
                };
            };
        };
        trace?: never;
    };
    "/api/Srs/heatmap": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    days?: number;
                    languageId?: number;
                    year?: number;
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsHeatmapDto"][];
                        "application/json": components["schemas"]["SrsHeatmapDto"][];
                        "text/json": components["schemas"]["SrsHeatmapDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/stats/detailed": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                    range?: string;
                    heatmapYear?: number;
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDetailedStatsDto"];
                        "application/json": components["schemas"]["SrsDetailedStatsDto"];
                        "text/json": components["schemas"]["SrsDetailedStatsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/info": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardInfoDto"];
                        "application/json": components["schemas"]["SrsCardInfoDto"];
                        "text/json": components["schemas"]["SrsCardInfoDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/words/{wordId}/card-info": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    wordId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardInfoDto"];
                        "application/json": components["schemas"]["SrsCardInfoDto"];
                        "text/json": components["schemas"]["SrsCardInfoDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/stats/simulate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsSimulationRequestDto"];
                    "text/json": components["schemas"]["SrsSimulationRequestDto"];
                    "application/*+json": components["schemas"]["SrsSimulationRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsSimulationResultDto"];
                        "application/json": components["schemas"]["SrsSimulationResultDto"];
                        "text/json": components["schemas"]["SrsSimulationResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/reading-credit/{wordId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    wordId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/stories": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsStoryListDto"][];
                        "application/json": components["schemas"]["SrsStoryListDto"][];
                        "text/json": components["schemas"]["SrsStoryListDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/analytics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsAnalyticsDto"];
                        "application/json": components["schemas"]["SrsAnalyticsDto"];
                        "text/json": components["schemas"]["SrsAnalyticsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/story-generate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsStoryGenerateRequest"];
                    "text/json": components["schemas"]["SrsStoryGenerateRequest"];
                    "application/*+json": components["schemas"]["SrsStoryGenerateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsStoryGenerateResponse"];
                        "application/json": components["schemas"]["SrsStoryGenerateResponse"];
                        "text/json": components["schemas"]["SrsStoryGenerateResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/terms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    onlyWithoutCard?: boolean;
                    page?: number;
                    pageSize?: number;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDeckSavedTermsPageDto"];
                        "application/json": components["schemas"]["SrsDeckSavedTermsPageDto"];
                        "text/json": components["schemas"]["SrsDeckSavedTermsPageDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/cards": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    stage?: string;
                    availability?: string;
                    tags?: string;
                    flag?: string;
                    leech?: boolean;
                    missingTranslation?: boolean;
                    exampleState?: string;
                    sortBy?: string;
                    page?: number;
                    pageSize?: number;
                    timezoneOffsetMinutes?: number;
                    deckId?: number;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDeckCardsPageDto"];
                        "application/json": components["schemas"]["SrsDeckCardsPageDto"];
                        "text/json": components["schemas"]["SrsDeckCardsPageDto"];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsCreateDeckCardDto"];
                    "text/json": components["schemas"]["SrsCreateDeckCardDto"];
                    "application/*+json": components["schemas"]["SrsCreateDeckCardDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCreateDeckCardResultDto"];
                        "application/json": components["schemas"]["SrsCreateDeckCardResultDto"];
                        "text/json": components["schemas"]["SrsCreateDeckCardResultDto"];
                    };
                };
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCreateDeckCardResultDto"];
                        "application/json": components["schemas"]["SrsCreateDeckCardResultDto"];
                        "text/json": components["schemas"]["SrsCreateDeckCardResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/cards/bulk": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsBulkCardActionRequestDto"];
                    "text/json": components["schemas"]["SrsBulkCardActionRequestDto"];
                    "application/*+json": components["schemas"]["SrsBulkCardActionRequestDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsBulkCardActionResultDto"];
                        "application/json": components["schemas"]["SrsBulkCardActionResultDto"];
                        "text/json": components["schemas"]["SrsBulkCardActionResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/cards/bulk/{operationId}/undo": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                    operationId: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsBulkUndoResultDto"];
                        "application/json": components["schemas"]["SrsBulkUndoResultDto"];
                        "text/json": components["schemas"]["SrsBulkUndoResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDeckSummaryDto"][];
                        "application/json": components["schemas"]["SrsDeckSummaryDto"][];
                        "text/json": components["schemas"]["SrsDeckSummaryDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/searches": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsSavedSearchDto"][];
                        "application/json": components["schemas"]["SrsSavedSearchDto"][];
                        "text/json": components["schemas"]["SrsSavedSearchDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsSaveSearchDto"];
                    "text/json": components["schemas"]["SrsSaveSearchDto"];
                    "application/*+json": components["schemas"]["SrsSaveSearchDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsSavedSearchDto"];
                        "application/json": components["schemas"]["SrsSavedSearchDto"];
                        "text/json": components["schemas"]["SrsSavedSearchDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/searches/{searchId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                    searchId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsSaveSearchDto"];
                    "text/json": components["schemas"]["SrsSaveSearchDto"];
                    "application/*+json": components["schemas"]["SrsSaveSearchDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsSavedSearchDto"];
                        "application/json": components["schemas"]["SrsSavedSearchDto"];
                        "text/json": components["schemas"]["SrsSavedSearchDto"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                    searchId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/practice": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsDeckPracticeRequest"];
                    "text/json": components["schemas"]["SrsDeckPracticeRequest"];
                    "application/*+json": components["schemas"]["SrsDeckPracticeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsDeckPracticeDto"];
                        "application/json": components["schemas"]["SrsDeckPracticeDto"];
                        "text/json": components["schemas"]["SrsDeckPracticeDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/named": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsNamedDeckDto"][];
                        "application/json": components["schemas"]["SrsNamedDeckDto"][];
                        "text/json": components["schemas"]["SrsNamedDeckDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsNamedDeckNameDto"];
                    "text/json": components["schemas"]["SrsNamedDeckNameDto"];
                    "application/*+json": components["schemas"]["SrsNamedDeckNameDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsNamedDeckDto"];
                        "application/json": components["schemas"]["SrsNamedDeckDto"];
                        "text/json": components["schemas"]["SrsNamedDeckDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/named/{deckId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                    deckId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsNamedDeckNameDto"];
                    "text/json": components["schemas"]["SrsNamedDeckNameDto"];
                    "application/*+json": components["schemas"]["SrsNamedDeckNameDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsNamedDeckDto"];
                        "application/json": components["schemas"]["SrsNamedDeckDto"];
                        "text/json": components["schemas"]["SrsNamedDeckDto"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                    deckId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    deckId?: number;
                    includeProgress?: boolean;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsPortableDeckDto"];
                        "application/json": components["schemas"]["SrsPortableDeckDto"];
                        "text/json": components["schemas"]["SrsPortableDeckDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsPortableImportDto"];
                    "text/json": components["schemas"]["SrsPortableImportDto"];
                    "application/*+json": components["schemas"]["SrsPortableImportDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsPortableImportResultDto"];
                        "application/json": components["schemas"]["SrsPortableImportResultDto"];
                        "text/json": components["schemas"]["SrsPortableImportResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/decks/{languageId}/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsPortableImportDto"];
                    "text/json": components["schemas"]["SrsPortableImportDto"];
                    "application/*+json": components["schemas"]["SrsPortableImportDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsPortableImportResultDto"];
                        "application/json": components["schemas"]["SrsPortableImportResultDto"];
                        "text/json": components["schemas"]["SrsPortableImportResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Srs/cards/{cardId}/schedule": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path: {
                    cardId: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SrsScheduleRepairDto"];
                    "text/json": components["schemas"]["SrsScheduleRepairDto"];
                    "application/*+json": components["schemas"]["SrsScheduleRepairDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SrsCardInfoDto"];
                        "application/json": components["schemas"]["SrsCardInfoDto"];
                        "text/json": components["schemas"]["SrsCardInfoDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/StoryGeneration": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["StoryGenerationRequest"];
                    "text/json": components["schemas"]["StoryGenerationRequest"];
                    "application/*+json": components["schemas"]["StoryGenerationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["StoryGenerationResponse"];
                        "application/json": components["schemas"]["StoryGenerationResponse"];
                        "text/json": components["schemas"]["StoryGenerationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Summarization": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["SummarizationRequest"];
                    "text/json": components["schemas"]["SummarizationRequest"];
                    "application/*+json": components["schemas"]["SummarizationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SummarizationResponse"];
                        "application/json": components["schemas"]["SummarizationResponse"];
                        "text/json": components["schemas"]["SummarizationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    liveCoverage?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextDto"][];
                        "application/json": components["schemas"]["TextDto"][];
                        "text/json": components["schemas"]["TextDto"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateTextDto"];
                    "text/json": components["schemas"]["CreateTextDto"];
                    "application/*+json": components["schemas"]["CreateTextDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextDto"];
                        "application/json": components["schemas"]["TextDto"];
                        "text/json": components["schemas"]["TextDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextDetailDto"];
                        "application/json": components["schemas"]["TextDetailDto"];
                        "text/json": components["schemas"]["TextDetailDto"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateTextDto"];
                    "text/json": components["schemas"]["UpdateTextDto"];
                    "application/*+json": components["schemas"]["UpdateTextDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/{id}/reader-vocabulary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    revision?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordDto"][];
                        "application/json": components["schemas"]["WordDto"][];
                        "text/json": components["schemas"]["WordDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/{id}/srt": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": string;
                        "application/json": string;
                        "text/json": string;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/{id}/word-linking-status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/recent": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["RecentTextDto"][];
                        "application/json": components["schemas"]["RecentTextDto"][];
                        "text/json": components["schemas"]["RecentTextDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/admin/relink-all": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/admin/recompute-stats": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/audio": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        Title: string;
                        /** Format: int32 */
                        LanguageId: number;
                        /** Format: binary */
                        AudioFile: string;
                        /** Format: binary */
                        SrtFile: string;
                        SegmentationProfile?: string;
                        Tag?: string;
                        /** Format: int32 */
                        FolderId?: number;
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextDto"];
                        "application/json": components["schemas"]["TextDto"];
                        "text/json": components["schemas"]["TextDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/audio/batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "multipart/form-data": {
                        /** Format: int32 */
                        LanguageId: number;
                        Tag?: string;
                        SegmentationProfile?: string;
                        /** Format: int32 */
                        FolderId?: number;
                        files?: string[];
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Texts/{textId}/complete": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: {
                    skipStats?: boolean;
                    clientEventId?: string;
                    repeat?: boolean;
                    sourceRevision?: string;
                };
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TextStatsDto"];
                        "application/json": components["schemas"]["TextStatsDto"];
                        "text/json": components["schemas"]["TextStatsDto"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/segmentation/thai-dict-v1/dictionary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Translation": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["TranslationRequest"];
                    "text/json": components["schemas"]["TranslationRequest"];
                    "application/*+json": components["schemas"]["TranslationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TranslationResponse"];
                        "application/json": components["schemas"]["TranslationResponse"];
                        "text/json": components["schemas"]["TranslationResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Translation/languages": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["LanguageInfo"][];
                        "application/json": components["schemas"]["LanguageInfo"][];
                        "text/json": components["schemas"]["LanguageInfo"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Translation/batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["BatchTranslationRequest"];
                    "text/json": components["schemas"]["BatchTranslationRequest"];
                    "application/*+json": components["schemas"]["BatchTranslationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": {
                            [key: string]: string;
                        };
                        "application/json": {
                            [key: string]: string;
                        };
                        "text/json": {
                            [key: string]: string;
                        };
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Translation/define": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    term?: string;
                    sourceLanguageCode?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordDefinitionResponse"];
                        "application/json": components["schemas"]["WordDefinitionResponse"];
                        "text/json": components["schemas"]["WordDefinitionResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/logListening": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["LogListeningRequest"];
                    "text/json": components["schemas"]["LogListeningRequest"];
                    "application/*+json": components["schemas"]["LogListeningRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/logManual": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["LogManualActivityRequest"];
                    "text/json": components["schemas"]["LogManualActivityRequest"];
                    "application/*+json": components["schemas"]["LogManualActivityRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/sentenceprogress/{textId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SentenceProgressDto"];
                        "application/json": components["schemas"]["SentenceProgressDto"];
                        "text/json": components["schemas"]["SentenceProgressDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/logSentenceRead": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["LogSentenceReadRequest"];
                    "text/json": components["schemas"]["LogSentenceReadRequest"];
                    "application/*+json": components["schemas"]["LogSentenceReadRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["SentenceProgressDto"];
                        "application/json": components["schemas"]["SentenceProgressDto"];
                        "text/json": components["schemas"]["SentenceProgressDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/reading": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    period?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ReadingStatsDto"];
                        "application/json": components["schemas"]["ReadingStatsDto"];
                        "text/json": components["schemas"]["ReadingStatsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/listening": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    period?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["ListeningStatsDto"];
                        "application/json": components["schemas"]["ListeningStatsDto"];
                        "text/json": components["schemas"]["ListeningStatsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/audiobookprogress": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateAudiobookProgressRequest"];
                    "text/json": components["schemas"]["UpdateAudiobookProgressRequest"];
                    "application/*+json": components["schemas"]["UpdateAudiobookProgressRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/audiobookprogress/{bookId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    bookId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/audiolessonprogress": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateAudioLessonProgressRequest"];
                    "text/json": components["schemas"]["UpdateAudioLessonProgressRequest"];
                    "application/*+json": components["schemas"]["UpdateAudioLessonProgressRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/activity/audiolessonprogress/{textId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    textId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Users/statistics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["UserStatisticsDto"];
                        "application/json": components["schemas"]["UserStatisticsDto"];
                        "text/json": components["schemas"]["UserStatisticsDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Users/reading-activity": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    period?: string;
                    timezoneOffsetMinutes?: number;
                    languageId?: number;
                    offset?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Users/listening-activity": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    period?: string;
                    timezoneOffsetMinutes?: number;
                    languageId?: number;
                    offset?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Users/known-words-activity": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    period?: string;
                    timezoneOffsetMinutes?: number;
                    languageId?: number;
                    offset?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Users/dashboard": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["DashboardDto"];
                        "application/json": components["schemas"]["DashboardDto"];
                        "text/json": components["schemas"]["DashboardDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Users/reset-statistics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/UserSettings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["UserSettingsDto"];
                        "application/json": components["schemas"]["UserSettingsDto"];
                        "text/json": components["schemas"]["UserSettingsDto"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: {
                    timezoneOffsetMinutes?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateUserSettingsDto"];
                    "text/json": components["schemas"]["UpdateUserSettingsDto"];
                    "application/*+json": components["schemas"]["UpdateUserSettingsDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["UserSettingsDto"];
                        "application/json": components["schemas"]["UserSettingsDto"];
                        "text/json": components["schemas"]["UserSettingsDto"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/UserSettings/audiobook-progress": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateAudiobookProgressDto"];
                    "text/json": components["schemas"]["UpdateAudiobookProgressDto"];
                    "application/*+json": components["schemas"]["UpdateAudiobookProgressDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/UserSettings/discord/report": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    period?: string;
                    days?: number;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/UserSettings/audio-storage-size": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AudioStorageSizeDto"];
                        "application/json": components["schemas"]["AudioStorageSizeDto"];
                        "text/json": components["schemas"]["AudioStorageSizeDto"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["CreateWordDto"];
                    "text/json": components["schemas"]["CreateWordDto"];
                    "application/*+json": components["schemas"]["CreateWordDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordResponseDto"];
                        "application/json": components["schemas"]["WordResponseDto"];
                        "text/json": components["schemas"]["WordResponseDto"];
                    };
                };
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordResponseDto"];
                        "application/json": components["schemas"]["WordResponseDto"];
                        "text/json": components["schemas"]["WordResponseDto"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordEditConflictDto"];
                        "application/json": components["schemas"]["WordEditConflictDto"];
                        "text/json": components["schemas"]["WordEditConflictDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordResponseDto"];
                        "application/json": components["schemas"]["WordResponseDto"];
                        "text/json": components["schemas"]["WordResponseDto"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["UpdateWordDto"];
                    "text/json": components["schemas"]["UpdateWordDto"];
                    "application/*+json": components["schemas"]["UpdateWordDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordResponseDto"];
                        "application/json": components["schemas"]["WordResponseDto"];
                        "text/json": components["schemas"]["WordResponseDto"];
                    };
                };
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordEditConflictDto"];
                        "application/json": components["schemas"]["WordEditConflictDto"];
                        "text/json": components["schemas"]["WordEditConflictDto"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordEditConflictDto"];
                        "application/json": components["schemas"]["WordEditConflictDto"];
                        "text/json": components["schemas"]["WordEditConflictDto"];
                    };
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/language/{languageId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    status?: string;
                    sortBy?: string;
                    searchTerm?: string;
                    skipSort?: boolean;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordResponseDto"][];
                        "application/json": components["schemas"]["WordResponseDto"][];
                        "text/json": components["schemas"]["WordResponseDto"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/language/{languageId}/paginated": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    page?: number;
                    pageSize?: number;
                    status?: string;
                    sortBy?: string;
                    searchTerm?: string;
                    includeSentences?: boolean;
                };
                header?: never;
                path: {
                    languageId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["WordResponseDtoPagedResult"];
                        "application/json": components["schemas"]["WordResponseDtoPagedResult"];
                        "text/json": components["schemas"]["WordResponseDtoPagedResult"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["AddTermBatchDto"];
                    "text/json": components["schemas"]["AddTermBatchDto"];
                    "application/*+json": components["schemas"]["AddTermBatchDto"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["AddTermsBatchResultDto"];
                        "application/json": components["schemas"]["AddTermsBatchResultDto"];
                        "text/json": components["schemas"]["AddTermsBatchResultDto"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    languageId?: number;
                    status?: string;
                    format?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["TermsImportRequest"];
                    "text/json": components["schemas"]["TermsImportRequest"];
                    "application/*+json": components["schemas"]["TermsImportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TermsImportSummary"];
                        "application/json": components["schemas"]["TermsImportSummary"];
                        "text/json": components["schemas"]["TermsImportSummary"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/Words/import/commit": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": components["schemas"]["TermsImportRequest"];
                    "text/json": components["schemas"]["TermsImportRequest"];
                    "application/*+json": components["schemas"]["TermsImportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "text/plain": components["schemas"]["TermsImportSummary"];
                        "application/json": components["schemas"]["TermsImportSummary"];
                        "text/json": components["schemas"]["TermsImportSummary"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
}
export type webhooks = Record<string, never>;
export interface components {
    schemas: {
        AccountBootstrapRequest: {
            token?: string | null;
            email?: string | null;
        };
        AccountChangeEmailRequest: {
            email?: string | null;
            currentPassword?: string | null;
        };
        AccountControls: {
            issuanceEnabled?: boolean;
            redemptionEnabled?: boolean;
            learnerAccessEnabled?: boolean;
        };
        AccountEmailRequest: {
            email?: string | null;
        };
        AccountGrantPasswordRequest: {
            token?: string | null;
            password?: string | null;
        };
        AccountGrantPreview: {
            email?: string | null;
        };
        AccountGrantPreviewRequest: {
            purpose?: string | null;
            token?: string | null;
        };
        AccountGrantRequest: {
            token?: string | null;
        };
        AccountStatus: {
            accountMode?: string | null;
            setupState?: string | null;
            needsSetup?: boolean;
            isAuthenticated?: boolean;
            /** Format: uuid */
            userId?: string | null;
            displayName?: string | null;
            capabilities?: string[] | null;
            /** Format: uuid */
            sessionContext?: string | null;
            /** Format: date-time */
            idleExpiresAt?: string | null;
            /** Format: date-time */
            absoluteExpiresAt?: string | null;
            /** Format: uuid */
            installationId?: string | null;
            email?: string | null;
        };
        AccuracyTrendDto: {
            date?: string | null;
            /** Format: int32 */
            totalReviews?: number;
            /** Format: int32 */
            goodReviews?: number;
            /** Format: double */
            retentionRate?: number;
        };
        AddNewsFeedDto: {
            url?: string | null;
            /** Format: int32 */
            languageId?: number;
        };
        AddTermBatchDto: {
            /** Format: int32 */
            languageId: number;
            terms: components["schemas"]["NewTermDto"][];
            keepExistingStatus?: boolean;
            /** Format: int32 */
            exampleTextId?: number | null;
        };
        AddTermsBatchResultDto: {
            message?: string | null;
            words?: components["schemas"]["WordResponseDto"][] | null;
        };
        AiPromptDefaultsDto: {
            sentenceTranslation?: string | null;
            selectionTranslation?: string | null;
            fullTextTranslation?: string | null;
            sentenceExplanation?: string | null;
            story?: string | null;
            summarization?: string | null;
            vocabularyPractice?: string | null;
        };
        AiProviderConfigDto: {
            baseUrl?: string | null;
            model?: string | null;
            translationModel?: string | null;
            explanationModel?: string | null;
            storyModel?: string | null;
            summarizationModel?: string | null;
        };
        AiProviderInfoDto: {
            id?: string | null;
            displayName?: string | null;
            baseUrl?: string | null;
            defaultModel?: string | null;
            keyPlaceholder?: string | null;
            keysUrl?: string | null;
            modelsUrl?: string | null;
            requiresBaseUrl?: boolean;
            apiKeyOptional?: boolean;
            supportsReasoning?: boolean;
        };
        AiProviderModelsDto: {
            models?: string[] | null;
            error?: string | null;
        };
        AiProviderTestResultDto: {
            success?: boolean;
            message?: string | null;
            details?: string | null;
        };
        AudioStorageSizeDto: {
            /** Format: int64 */
            totalSizeBytes?: number;
            /** Format: double */
            totalSizeMB?: number;
            /** Format: double */
            totalSizeGB?: number;
            /** Format: int32 */
            totalFiles?: number;
        };
        AudiobookTrack: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            bookId: number;
            book?: components["schemas"]["Book"];
            filePath: string;
            /** Format: int32 */
            trackNumber: number;
            /** Format: double */
            duration?: number | null;
        };
        AudiobookTrackDto: {
            /** Format: int32 */
            trackId?: number;
            filePath?: string | null;
            /** Format: int32 */
            trackNumber?: number;
            /** Format: double */
            duration?: number | null;
        };
        BatchTranslationRequest: {
            words?: string[] | null;
            targetLanguageCode?: string | null;
            sourceLanguageCode?: string | null;
        };
        Book: {
            /** Format: int32 */
            bookId?: number;
            title: string;
            description?: string | null;
            coverImagePath?: string | null;
            author?: string | null;
            isbn13?: string | null;
            publisher?: string | null;
            /** Format: date-time */
            releaseDate?: string | null;
            /** Format: int32 */
            pageCount?: number | null;
            /** Format: int32 */
            hardcoverBookId?: number | null;
            /** Format: int32 */
            hardcoverEditionId?: number | null;
            hardcoverSlug?: string | null;
            /** Format: int32 */
            hardcoverUserBookId?: number | null;
            /** Format: int32 */
            hardcoverUserBookReadId?: number | null;
            /** Format: date-time */
            hardcoverMatchedAt?: string | null;
            /** Format: date-time */
            hardcoverLastSyncedAt?: string | null;
            hardcoverAutoMatchDisabled?: boolean;
            /** Format: double */
            hardcoverPendingRating?: number | null;
            /** Format: uuid */
            hardcoverPendingRatingId?: string | null;
            /** Format: int32 */
            hardcoverPendingRatingBookId?: number | null;
            /** Format: int32 */
            hardcoverPendingFinishAfterReadId?: number | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: int32 */
            lastReadPartId?: number | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: date-time */
            lastReadAt?: string | null;
            isFinished?: boolean;
            /** Format: date-time */
            rereadStartedAt?: string | null;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            readTextIds?: number[] | null;
            /** Format: uuid */
            userId?: string;
            /** Format: int32 */
            languageId?: number;
            /** Format: int32 */
            lastReadTextId?: number | null;
            /** Format: int32 */
            folderId?: number | null;
            /** Format: int32 */
            sortOrder?: number;
            user?: components["schemas"]["User"];
            language?: components["schemas"]["Language"];
            lastReadText?: components["schemas"]["Text"];
            texts?: components["schemas"]["Text"][] | null;
            folder?: components["schemas"]["Folder"];
            bookTags?: components["schemas"]["BookTag"][] | null;
            audiobookTracks?: components["schemas"]["AudiobookTrack"][] | null;
        };
        BookDetailDto: {
            /** Format: int32 */
            bookId?: number;
            /** Format: int32 */
            folderId?: number | null;
            title?: string | null;
            description?: string | null;
            coverImagePath?: string | null;
            author?: string | null;
            isbn13?: string | null;
            publisher?: string | null;
            /** Format: date-time */
            releaseDate?: string | null;
            /** Format: int32 */
            pageCount?: number | null;
            languageName?: string | null;
            /** Format: int32 */
            languageId?: number;
            /** Format: date-time */
            createdAt?: string;
            /** Format: int32 */
            lastReadTextId?: number | null;
            /** Format: int32 */
            hardcoverBookId?: number | null;
            /** Format: int32 */
            hardcoverEditionId?: number | null;
            hardcoverSlug?: string | null;
            /** Format: int32 */
            hardcoverUserBookId?: number | null;
            /** Format: date-time */
            hardcoverMatchedAt?: string | null;
            /** Format: date-time */
            hardcoverLastSyncedAt?: string | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            isFinished?: boolean;
            /** Format: date-time */
            rereadStartedAt?: string | null;
            /** Format: date-time */
            undoFinishAt?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
            parts?: components["schemas"]["TextPartDto"][] | null;
            tags?: components["schemas"]["TagDto"][] | null;
            audiobookTracks?: components["schemas"]["AudiobookTrackDto"][] | null;
        };
        BookDto: {
            /** Format: int32 */
            bookId?: number;
            title?: string | null;
            description?: string | null;
            coverImagePath?: string | null;
            author?: string | null;
            isbn13?: string | null;
            publisher?: string | null;
            /** Format: date-time */
            releaseDate?: string | null;
            /** Format: int32 */
            pageCount?: number | null;
            languageName?: string | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: int32 */
            partCount?: number;
            /** Format: int32 */
            finishedPartCount?: number;
            /** Format: int32 */
            lastReadTextId?: number | null;
            /** Format: date-time */
            lastReadAt?: string | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
            isFinished?: boolean;
            /** Format: int32 */
            hardcoverBookId?: number | null;
            /** Format: int32 */
            hardcoverEditionId?: number | null;
            hardcoverSlug?: string | null;
            /** Format: int32 */
            hardcoverUserBookId?: number | null;
            /** Format: date-time */
            hardcoverMatchedAt?: string | null;
            /** Format: date-time */
            hardcoverLastSyncedAt?: string | null;
            /** Format: double */
            readonly completionPercentage?: number;
            tags?: string[] | null;
            /** Format: int32 */
            folderId?: number | null;
            /** Format: int32 */
            sortOrder?: number;
        };
        BookStatsDto: {
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: double */
            completionPercentage?: number;
            isFinished?: boolean;
        };
        BookTag: {
            /** Format: int32 */
            bookId?: number;
            book?: components["schemas"]["Book"];
            /** Format: int32 */
            tagId?: number;
            tag?: components["schemas"]["Tag"];
        };
        BreadcrumbDto: {
            /** Format: int32 */
            folderId?: number;
            name?: string | null;
        };
        ChangePasswordRequest: {
            currentPassword?: string | null;
            newPassword?: string | null;
        };
        ChapterPreviewDto: {
            /** Format: int32 */
            index?: number;
            title?: string | null;
            snippet?: string | null;
            /** Format: int32 */
            characterCount?: number;
            /** Format: int32 */
            estimatedWordCount?: number;
        };
        ClosedPeriodDto: {
            /** Format: date */
            periodStart?: string;
            /** Format: date */
            periodEnd?: string;
            /** Format: int64 */
            finalProgress?: number;
            /** Format: int64 */
            targetAtTime?: number;
            completed?: boolean;
        };
        CompleteLessonDto: {
            /** Format: int32 */
            textId: number;
            clientEventId?: string | null;
            repeat?: boolean;
            sourceRevision?: string | null;
        };
        CreateBookDto: {
            title: string;
            description?: string | null;
            /** Format: int32 */
            languageId: number;
            content?: string | null;
            segmentationProfile?: string | null;
            splitMethod: string;
            /** Format: int32 */
            maxSegmentSize: number;
            subSplitOversized?: boolean;
            tags?: string[] | null;
            chapterTitles?: string[] | null;
            chapterGroupings?: number[][] | null;
            /** Format: int32 */
            folderId?: number | null;
        };
        CreateFolderDto: {
            name: string;
            /** Format: int32 */
            parentFolderId?: number | null;
            color?: string | null;
            /** Format: int32 */
            languageId?: number | null;
        };
        CreateGoalDto: {
            /** Format: int32 */
            languageId?: number | null;
            goalType?: components["schemas"]["GoalType"];
            mode?: components["schemas"]["GoalMode"];
            recurrence?: components["schemas"]["GoalRecurrence"];
            /** Format: int64 */
            targetValue?: number;
            /** Format: date */
            deadline?: string | null;
            title?: string | null;
        };
        CreateProfileRequest: {
            displayName?: string | null;
            password?: string | null;
        };
        CreateTextDto: {
            title: string;
            content: string;
            segmentationProfile?: string | null;
            /** Format: int32 */
            languageId: number;
            tag?: string | null;
            /** Format: int32 */
            folderId?: number | null;
        };
        CreateWordDto: {
            replaceExisting?: boolean;
            translationOnly?: boolean;
            /** Format: date-time */
            statusUpdatedAt?: string | null;
            /** Format: int32 */
            textId: number;
            term: string;
            /** Format: int32 */
            status: number;
            translation?: string | null;
            sentence?: string | null;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
            /** Format: date-time */
            translationUpdatedAt?: string | null;
            expectedRevision?: string | null;
        };
        DailyCountDto: {
            date?: string | null;
            /** Format: int32 */
            count?: number;
        };
        DashboardDto: {
            /** Format: int32 */
            totalKnownWords?: number;
            /** Format: int64 */
            totalReadingSecondsWeek?: number;
            /** Format: int32 */
            totalWordsReadWeek?: number;
            /** Format: int64 */
            totalListeningSecondsWeek?: number;
            /** Format: int32 */
            totalLanguages?: number;
            languages?: components["schemas"]["DashboardLanguageDto"][] | null;
        };
        DashboardLanguageDto: {
            /** Format: int32 */
            languageId?: number;
            languageCode?: string | null;
            languageName?: string | null;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            totalWords?: number;
            cefrLevel?: string | null;
            nextCefrLevel?: string | null;
            /** Format: int32 */
            knownWordsToNextLevel?: number;
            /** Format: int32 */
            bandProgressPercent?: number;
            isCefrApproximate?: boolean;
            /** Format: int32 */
            todayWordsRead?: number;
            /** Format: int32 */
            todayListeningSeconds?: number;
            /** Format: int32 */
            weekWordsRead?: number;
            /** Format: int32 */
            weekListeningSeconds?: number;
            /** Format: int32 */
            currentReadingStreakDays?: number;
            last14DaysWords?: components["schemas"]["DailyCountDto"][] | null;
            /** Format: int32 */
            continueReadingTextId?: number | null;
            /** Format: date-time */
            lastActivityAt?: string | null;
        };
        FinishBookRequest: {
            /** Format: double */
            rating?: number | null;
        };
        Folder: {
            /** Format: int32 */
            folderId?: number;
            name: string;
            /** Format: int32 */
            parentFolderId?: number | null;
            /** Format: int32 */
            sortOrder?: number;
            color?: string | null;
            /** Format: uuid */
            userId?: string;
            /** Format: int32 */
            languageId?: number | null;
            /** Format: date-time */
            createdAt?: string;
            user?: components["schemas"]["User"];
            language?: components["schemas"]["Language"];
            parentFolder?: components["schemas"]["Folder"];
            childFolders?: components["schemas"]["Folder"][] | null;
            texts?: components["schemas"]["Text"][] | null;
            books?: components["schemas"]["Book"][] | null;
        };
        FolderDto: {
            /** Format: int32 */
            folderId?: number;
            name?: string | null;
            /** Format: int32 */
            parentFolderId?: number | null;
            /** Format: int32 */
            sortOrder?: number;
            color?: string | null;
            /** Format: int32 */
            languageId?: number | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: int32 */
            itemCount?: number;
            /** Format: int32 */
            newsFeedId?: number | null;
        };
        /**
         * Format: int32
         * @enum {integer}
         */
        GoalMode: 1 | 2;
        GoalProgressDto: {
            /** Format: int32 */
            goalId?: number;
            /** Format: uuid */
            userId?: string;
            /** Format: int32 */
            languageId?: number | null;
            languageName?: string | null;
            goalType?: components["schemas"]["GoalType"];
            mode?: components["schemas"]["GoalMode"];
            recurrence?: components["schemas"]["GoalRecurrence"];
            /** Format: int64 */
            targetValue?: number;
            /** Format: int64 */
            baselineValue?: number;
            /** Format: int64 */
            progress?: number;
            /** Format: double */
            percentComplete?: number;
            /** Format: date */
            deadline?: string | null;
            /** Format: date */
            currentPeriodStart?: string | null;
            /** Format: date */
            currentPeriodEnd?: string | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            completedAt?: string | null;
            /** Format: date-time */
            archivedAt?: string | null;
            title?: string | null;
            state?: string | null;
            pace?: string | null;
            /** Format: int64 */
            expectedAtToday?: number | null;
            /** Format: int64 */
            remainingToTarget?: number | null;
            /** Format: date */
            inferredFinishOn?: string | null;
            lastClosedPeriod?: components["schemas"]["ClosedPeriodDto"];
        };
        /**
         * Format: int32
         * @enum {integer}
         */
        GoalRecurrence: 0 | 1 | 2;
        GoalSuggestionDto: {
            /** Format: int64 */
            suggestedTarget?: number;
            /** Format: int64 */
            currentMetric?: number;
            /** Format: int64 */
            last7DaysTotal?: number;
            /** Format: int64 */
            last30DaysTotal?: number;
        };
        /**
         * Format: int32
         * @enum {integer}
         */
        GoalType: 1 | 2 | 3;
        GradeDistributionDto: {
            /** Format: int32 */
            grade?: number;
            /** Format: int32 */
            count?: number;
        };
        HardcoverBookCandidate: {
            /** Format: int32 */
            bookId?: number;
            /** Format: int32 */
            editionId?: number | null;
            title?: string | null;
            slug?: string | null;
            description?: string | null;
            author?: string | null;
            isbn13?: string | null;
            publisher?: string | null;
            /** Format: date-time */
            releaseDate?: string | null;
            /** Format: int32 */
            pages?: number | null;
            imageUrl?: string | null;
            /** Format: double */
            score?: number;
            editions?: components["schemas"]["HardcoverEditionOption"][] | null;
        };
        HardcoverConnectionResult: {
            configured?: boolean;
            connected?: boolean;
            syncEnabled?: boolean;
            /** Format: int32 */
            hardcoverUserId?: number | null;
            username?: string | null;
            message?: string | null;
        };
        HardcoverEditionOption: {
            /** Format: int32 */
            editionId?: number;
            title?: string | null;
            language?: string | null;
            languageCode?: string | null;
            format?: string | null;
            /** Format: int32 */
            pages?: number | null;
            isbn13?: string | null;
            publisher?: string | null;
            imageUrl?: string | null;
        };
        HardcoverMatchRequest: {
            /** Format: int32 */
            hardcoverBookId?: number | null;
            /** Format: int32 */
            hardcoverEditionId?: number | null;
            query?: string | null;
        };
        HardcoverMatchResult: {
            applied?: boolean;
            appliedCandidate?: components["schemas"]["HardcoverBookCandidate"];
            candidates?: components["schemas"]["HardcoverBookCandidate"][] | null;
            message?: string | null;
        };
        HardcoverMetadataImportResult: {
            success?: boolean;
            updatedFields?: string[] | null;
            candidates?: components["schemas"]["HardcoverBookCandidate"][] | null;
            message?: string | null;
        };
        HardcoverProgressSyncResult: {
            /** Format: int32 */
            bookId?: number;
            success?: boolean;
            skipped?: boolean;
            /** Format: double */
            completionPercentage?: number;
            /** Format: int32 */
            statusId?: number | null;
            /** Format: int32 */
            progressPages?: number | null;
            message?: string | null;
        };
        HardcoverSyncAllResult: {
            results?: components["schemas"]["HardcoverProgressSyncResult"][] | null;
            message?: string | null;
        };
        ImportBookmarksRequest: {
            texts?: components["schemas"]["ImportedTextBookmarks"][] | null;
        };
        ImportBookmarksResult: {
            /** Format: int32 */
            imported?: number;
            /** Format: int32 */
            skippedTexts?: number;
        };
        ImportNewsEntriesDto: {
            keys?: string[] | null;
        };
        ImportTerm: {
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            status?: number | null;
            language?: string | null;
        };
        ImportedTextBookmarks: {
            /** Format: int32 */
            textId?: number;
            sentenceIndices?: number[] | null;
            /** Format: int32 */
            lastSentenceIndex?: number | null;
        };
        Language: {
            /** Format: int32 */
            languageId?: number;
            name: string;
            code: string;
            /** Format: int32 */
            wordsRead?: number;
            showRomanization: boolean;
            rightToLeft: boolean;
            parserType: string;
            characterSubstitutions?: string | null;
            splitSentences: string;
            wordCharacters: string;
            isActiveForTranslation: boolean;
            deepLTargetCode?: string | null;
            geminiTargetCode?: string | null;
            books?: components["schemas"]["Book"][] | null;
            texts?: components["schemas"]["Text"][] | null;
            words?: components["schemas"]["Word"][] | null;
            dictionaries?: components["schemas"]["LanguageDictionary"][] | null;
            sentenceSplitExceptions?: components["schemas"]["LanguageSentenceSplitException"][] | null;
        };
        LanguageDictionary: {
            /** Format: int32 */
            dictionaryId?: number;
            /** Format: int32 */
            languageId: number;
            purpose: string;
            displayType: string;
            urlTemplate: string;
            isActive: boolean;
            /** Format: int32 */
            sortOrder: number;
        };
        LanguageInfo: {
            code?: string | null;
            name?: string | null;
        };
        LanguageListeningStat: {
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            /** Format: int32 */
            totalSeconds?: number;
        };
        LanguageReadingStat: {
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            /** Format: int32 */
            totalWords?: number;
        };
        LanguageSentenceSplitException: {
            /** Format: int32 */
            exceptionId?: number;
            /** Format: int32 */
            languageId: number;
            exceptionString: string;
        };
        LanguageStatisticsDto: {
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            languageCode?: string | null;
            /** Format: int32 */
            wordCount?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: int32 */
            totalWordsRead?: number;
            /** Format: int32 */
            totalTextsCompleted?: number;
            /** Format: int32 */
            totalSecondsListened?: number;
            /** Format: int32 */
            bookCount?: number;
            /** Format: int32 */
            finishedBookCount?: number;
            cefrLevel?: string | null;
            nextCefrLevel?: string | null;
            /** Format: int32 */
            knownWordsToNextLevel?: number;
            /** Format: int32 */
            bandProgressPercent?: number;
            isCefrApproximate?: boolean;
        };
        LearnerAccount: {
            /** Format: uuid */
            id?: string;
            displayName?: string | null;
            email?: string | null;
            enabled?: boolean;
        };
        LearnerInvitation: {
            /** Format: uuid */
            id?: string;
            email?: string | null;
            /** Format: date-time */
            expiresAt?: string;
            state?: string | null;
        };
        LeechCardDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            lapseCount?: number;
            /** Format: int32 */
            wordStatus?: number;
            /** Format: double */
            difficulty?: number | null;
            isSuspended?: boolean;
        };
        LegacyBackupCommitRequest: {
            /** Format: uuid */
            previewId?: string;
            sha256?: string | null;
        };
        LessonListeningCredit: {
            /** Format: int32 */
            textId?: number;
            sourceRevision?: string | null;
            /** Format: double */
            playedSeconds?: number;
            /** Format: double */
            audioDurationSeconds?: number;
        };
        LessonStudyDto: {
            /** Format: double */
            readCount?: number;
            /** Format: double */
            listenCount?: number;
        };
        LibraryBookDto: {
            /** Format: int32 */
            bookId?: number;
            title?: string | null;
            author?: string | null;
            /** Format: date-time */
            createdAt?: string;
            description?: string | null;
            coverImagePath?: string | null;
            languageName?: string | null;
            /** Format: int32 */
            partCount?: number;
            /** Format: int32 */
            finishedPartCount?: number;
            /** Format: int32 */
            lastReadTextId?: number | null;
            /** Format: date-time */
            lastReadAt?: string | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
            isFinished?: boolean;
            /** Format: int32 */
            sortOrder?: number;
            /** Format: int32 */
            folderId?: number | null;
            tags?: string[] | null;
            /** Format: double */
            readonly completionPercentage?: number;
        };
        LibraryContentsDto: {
            currentFolder?: components["schemas"]["FolderDto"];
            breadcrumbs?: components["schemas"]["BreadcrumbDto"][] | null;
            folders?: components["schemas"]["FolderDto"][] | null;
            books?: components["schemas"]["LibraryBookDto"][] | null;
            texts?: components["schemas"]["LibraryTextDto"][] | null;
        };
        LibrarySearchBookDto: {
            /** Format: int32 */
            bookId?: number;
            title?: string | null;
            author?: string | null;
            languageName?: string | null;
            tags?: string[] | null;
            isFinished?: boolean;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            folderId?: number | null;
            folderPath?: string | null;
        };
        LibrarySearchFolderDto: {
            /** Format: int32 */
            folderId?: number;
            name?: string | null;
            /** Format: int32 */
            parentFolderId?: number | null;
            folderPath?: string | null;
        };
        LibrarySearchResultDto: {
            hasMore?: boolean;
            folders?: components["schemas"]["LibrarySearchFolderDto"][] | null;
            books?: components["schemas"]["LibrarySearchBookDto"][] | null;
            texts?: components["schemas"]["LibrarySearchTextDto"][] | null;
        };
        LibrarySearchTextDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            languageName?: string | null;
            isAudioLesson?: boolean;
            tag?: string | null;
            isFinished?: boolean;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            folderId?: number | null;
            folderPath?: string | null;
        };
        LibraryTextDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            languageName?: string | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            lastAccessedAt?: string | null;
            tag?: string | null;
            isAudioLesson?: boolean;
            isFinished?: boolean;
            /** Format: double */
            readCount?: number;
            /** Format: double */
            listenCount?: number;
            /** Format: int32 */
            sortOrder?: number;
            /** Format: int32 */
            folderId?: number | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            imagePath?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
        };
        ListeningStatsDto: {
            /** Format: int32 */
            totalListeningSeconds?: number;
            listeningByDate?: {
                [key: string]: number;
            } | null;
            listeningByLanguage?: components["schemas"]["LanguageListeningStat"][] | null;
        };
        LogLessonListenRequest: {
            clientEventId: string;
            sourceRevision: string;
            /** Format: int32 */
            durationSeconds?: number;
        };
        LogListeningRequest: {
            /** Format: int32 */
            languageId?: number;
            /** Format: int32 */
            durationSeconds?: number;
            clientEventId?: string | null;
            lesson?: components["schemas"]["LessonListeningCredit"];
        };
        LogManualActivityRequest: {
            /** Format: int32 */
            languageId: number;
            /** Format: int32 */
            wordCount?: number | null;
            /** Format: int32 */
            listeningDurationSeconds?: number | null;
        };
        LogSentenceReadRequest: {
            /** Format: int32 */
            textId: number;
            segments?: components["schemas"]["SentenceSegmentDto"][] | null;
            sourceRevision?: string | null;
            legacySegments?: components["schemas"]["SentenceSegmentDto"][] | null;
            /** Format: int32 */
            currentSegmentIndex?: number | null;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
        };
        LoginRequest: {
            password?: string | null;
            recoveryToken?: string | null;
            email?: string | null;
        };
        MoveItemsDto: {
            textIds?: number[] | null;
            bookIds?: number[] | null;
            folderIds?: number[] | null;
            /** Format: int32 */
            targetFolderId?: number | null;
        };
        MpvAutoTranslateRequestDto: {
            /** Format: int32 */
            textId?: number;
            force?: boolean;
        };
        MpvAutoTranslateResponseDto: {
            skipped?: boolean;
            reason?: string | null;
            /** Format: int32 */
            translatedCount?: number;
            capped?: boolean;
            words?: components["schemas"]["MpvAutoTranslatedWordDto"][] | null;
        };
        MpvAutoTranslatedWordDto: {
            term?: string | null;
            /** Format: int32 */
            wordId?: number;
            /** Format: int32 */
            status?: number;
            translation?: string | null;
        };
        MpvCueInputDto: {
            /** Format: double */
            startSeconds?: number;
            /** Format: double */
            endSeconds?: number;
            text?: string | null;
        };
        MpvCueResponseDto: {
            /** Format: double */
            startSeconds?: number;
            /** Format: double */
            endSeconds?: number;
            text?: string | null;
            tokens?: components["schemas"]["MpvCueTokenDto"][] | null;
        };
        MpvCueTokenDto: {
            text?: string | null;
            term?: string | null;
            isWord?: boolean;
            /** Format: int32 */
            wordId?: number | null;
            /** Format: int32 */
            status?: number;
            translation?: string | null;
        };
        MpvLanguageDto: {
            /** Format: int32 */
            languageId?: number;
            name?: string | null;
            code?: string | null;
            parserType?: string | null;
            rightToLeft?: boolean;
        };
        MpvLanguagesResponseDto: {
            translationTargetLanguageCode?: string | null;
            pauseOnWordClick?: boolean;
            autoTranslateWords?: boolean;
            autoTranslateOnOpen?: boolean;
            /** Format: int32 */
            autoTranslateWordStatus?: number;
            wordTranslationProvider?: string | null;
            /** Format: int32 */
            defaultLanguageId?: number;
            languages?: components["schemas"]["MpvLanguageDto"][] | null;
        };
        MpvLookupRequestDto: {
            /** Format: int32 */
            languageId?: number;
            term?: string | null;
            sentenceContext?: string | null;
            targetLanguageCode?: string | null;
            mode?: string | null;
            includeSentenceTranslation?: boolean;
        };
        MpvLookupResponseDto: {
            term?: string | null;
            translation?: string | null;
            provider?: string | null;
            sentenceTranslation?: string | null;
        };
        MpvSessionRequestDto: {
            /** Format: int32 */
            languageId?: number;
            title?: string | null;
            cues?: components["schemas"]["MpvCueInputDto"][] | null;
        };
        MpvSessionResponseDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            /** Format: int32 */
            folderId?: number;
            /** Format: int32 */
            languageId?: number;
            languageCode?: string | null;
            studyRevision?: string | null;
            cues?: components["schemas"]["MpvCueResponseDto"][] | null;
        };
        NewTermDto: {
            term: string;
            translation?: string | null;
            sentence?: string | null;
            /** Format: int32 */
            status?: number | null;
        };
        NewsEntryOutcomeDto: {
            key?: string | null;
            status?: string | null;
            /** Format: int32 */
            textId?: number | null;
        };
        NewsFeed: {
            /** Format: int32 */
            newsFeedId?: number;
            /** Format: uuid */
            userId?: string;
            url: string;
            title: string;
            /** Format: int32 */
            languageId?: number;
            /** Format: int32 */
            folderId?: number | null;
            enabled?: boolean;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            lastCheckedAt?: string | null;
            /** Format: date-time */
            lastSuccessAt?: string | null;
            lastError?: string | null;
            /** Format: int32 */
            consecutiveFailures?: number;
            user?: components["schemas"]["User"];
            language?: components["schemas"]["Language"];
            folder?: components["schemas"]["Folder"];
        };
        NewsFeedDto: {
            /** Format: int32 */
            newsFeedId?: number;
            url?: string | null;
            title?: string | null;
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            /** Format: int32 */
            folderId?: number | null;
            enabled?: boolean;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            lastCheckedAt?: string | null;
            /** Format: date-time */
            lastSuccessAt?: string | null;
            lastError?: string | null;
            /** Format: int32 */
            importedLast24Hours?: number;
            /** Format: int32 */
            articleCount?: number;
        };
        NewsFeedEntriesDto: {
            feed?: components["schemas"]["NewsFeedDto"];
            entries?: components["schemas"]["NewsFeedEntryDto"][] | null;
        };
        NewsFeedEntryDto: {
            key?: string | null;
            title?: string | null;
            link?: string | null;
            /** Format: date-time */
            publishedAt?: string | null;
            summary?: string | null;
            status?: string | null;
            /** Format: int32 */
            textId?: number | null;
            /** Format: int32 */
            wordCount?: number | null;
        };
        NewsFeedFetchResultDto: {
            success?: boolean;
            /** Format: int32 */
            imported?: number;
            /** Format: int32 */
            skipped?: number;
            message?: string | null;
            feed?: components["schemas"]["NewsFeedDto"];
            entries?: components["schemas"]["NewsEntryOutcomeDto"][] | null;
        };
        NextLessonDto: {
            /** Format: int32 */
            textId?: number | null;
        };
        PersonalBackupRestoreRequest: {
            /** Format: uuid */
            previewId?: string;
            confirmRestore?: boolean;
        };
        ProblemDetails: {
            type?: string | null;
            title?: string | null;
            /** Format: int32 */
            status?: number | null;
            detail?: string | null;
            instance?: string | null;
        } & {
            [key: string]: unknown;
        };
        ProfileSummary: {
            /** Format: uuid */
            id?: string;
            displayName?: string | null;
            isLocked?: boolean;
        };
        ReSplitRequestDto: {
            splitMethod: string;
            /** Format: int32 */
            maxSegmentSize: number;
            subSplitOversized?: boolean;
            chapterTitles?: string[] | null;
            chapterGroupings?: number[][] | null;
        };
        ReaderContentBlock: {
            type?: string | null;
            text?: string | null;
            imageUrl?: string | null;
            altText?: string | null;
            caption?: string | null;
            meta?: {
                [key: string]: string;
            } | null;
        };
        ReadingStatsDto: {
            /** Format: int32 */
            totalWordsRead?: number;
            activityByDate?: {
                [key: string]: number;
            } | null;
            activityByLanguage?: components["schemas"]["LanguageReadingStat"][] | null;
        };
        RecentTextDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            languageName?: string | null;
            /** Format: date-time */
            lastAccessedAt?: string | null;
            isAudioLesson?: boolean;
            /** Format: int32 */
            bookId?: number | null;
            bookTitle?: string | null;
            /** Format: int32 */
            partNumber?: number | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            readWords?: number | null;
            preview?: string | null;
            coverImagePath?: string | null;
            isFinished?: boolean;
            /** Format: double */
            audioPositionSeconds?: number | null;
            /** Format: double */
            audioDurationSeconds?: number | null;
            nextLesson?: components["schemas"]["RecentTextDto"];
        };
        RenameProfileRequest: {
            displayName?: string | null;
        };
        ReorderItemDto: {
            /** Format: int32 */
            id?: number;
            type?: string | null;
            /** Format: int32 */
            sortOrder?: number;
        };
        ReorderItemsDto: {
            /** Format: int32 */
            folderId?: number | null;
            items?: components["schemas"]["ReorderItemDto"][] | null;
        };
        RetentionByStatusDto: {
            /** Format: int32 */
            status?: number;
            /** Format: int32 */
            totalReviews?: number;
            /** Format: int32 */
            goodReviews?: number;
            /** Format: double */
            retentionRate?: number;
        };
        ReviewsPerDayDto: {
            date?: string | null;
            /** Format: int32 */
            count?: number;
        };
        SelectProfileRequest: {
            /** Format: uuid */
            profileId?: string;
            password?: string | null;
        };
        SelectionTranslationRequest: {
            selectedText?: string | null;
            sentenceContext?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        SelectionTranslationResponse: {
            selectedText?: string | null;
            sentenceContext?: string | null;
            translatedText?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        SentenceExplanationResponse: {
            originalText?: string | null;
            explanationText?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        SentenceProgressDto: {
            /** Format: int32 */
            textId?: number;
            creditedSegmentIndices?: number[] | null;
            /** Format: int32 */
            creditedWordCount?: number;
            /** Format: int32 */
            lastSegmentIndex?: number | null;
            /** Format: date-time */
            cursorUpdatedAt?: string | null;
            /** Format: date-time */
            cursorResetAt?: string | null;
            /** Format: date-time */
            serverTime?: string;
            sourceCoverage?: components["schemas"]["SentenceSourceCoverage"];
        };
        SentenceSegmentDto: {
            /** Format: int32 */
            segmentIndex: number;
            segmentText: string;
            /** Format: int32 */
            sourceStart?: number | null;
            sourceText?: string | null;
        };
        SentenceSourceCoverage: {
            sourceRevision: string;
            ranges: components["schemas"]["SentenceSourceRange"][];
            legacyIndices: number[];
        };
        SentenceSourceRange: {
            /** Format: int32 */
            start: number;
            /** Format: int32 */
            end: number;
        };
        SentenceTranslationRequest: {
            text?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        SentenceTranslationResponse: {
            originalText?: string | null;
            translatedText?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        SetBookmarkRequest: {
            bookmarked?: boolean;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
        };
        SetLessonStudyCountRequest: {
            clientEventId: string;
            sourceRevision: string;
            kind: string;
            /** Format: double */
            count?: number;
            /** Format: double */
            expectedCount?: number;
        };
        SetupRequest: {
            password?: string | null;
            setupToken?: string | null;
        };
        SplitPreviewDto: {
            chapters?: components["schemas"]["ChapterPreviewDto"][] | null;
            /** Format: int32 */
            totalCharacters?: number;
            detectionMethod?: string | null;
        };
        SrsAddedCardsBucketDto: {
            date?: string | null;
            label?: string | null;
            /** Format: int32 */
            count?: number;
            /** Format: int32 */
            cumulative?: number;
        };
        SrsAddedCardsSectionDto: {
            /** Format: int32 */
            priorCount?: number;
            /** Format: int32 */
            totalAdded?: number;
            /** Format: double */
            avgPerDay?: number;
            buckets?: components["schemas"]["SrsAddedCardsBucketDto"][] | null;
        };
        SrsAnalyticsDto: {
            retentionByStatus?: components["schemas"]["RetentionByStatusDto"][] | null;
            accuracyTrend?: components["schemas"]["AccuracyTrendDto"][] | null;
            gradeDistribution?: components["schemas"]["GradeDistributionDto"][] | null;
            reviewsPerDay?: components["schemas"]["ReviewsPerDayDto"][] | null;
            leechCards?: components["schemas"]["LeechCardDto"][] | null;
            /** Format: int32 */
            leechThreshold?: number;
            /** Format: int32 */
            cardsMaturedThisWeek?: number;
            /** Format: int32 */
            totalReviewsLast30Days?: number;
            /** Format: double */
            avgReviewsPerDay?: number;
        };
        SrsAnswerButtonGroupDto: {
            /** Format: int32 */
            again?: number;
            /** Format: int32 */
            hard?: number;
            /** Format: int32 */
            good?: number;
            /** Format: int32 */
            easy?: number;
            /** Format: int32 */
            total?: number;
            /** Format: int32 */
            passed?: number;
            /** Format: double */
            passRatePct?: number | null;
        };
        SrsAnswerButtonsDto: {
            learning?: components["schemas"]["SrsAnswerButtonGroupDto"];
            relearning?: components["schemas"]["SrsAnswerButtonGroupDto"];
            young?: components["schemas"]["SrsAnswerButtonGroupDto"];
            mature?: components["schemas"]["SrsAnswerButtonGroupDto"];
        };
        SrsBulkCardActionRequestDto: {
            operationId: string;
            action: string;
            cardIds: number[];
            tags?: string[] | null;
            /** Format: int32 */
            destinationDeckId?: number | null;
        };
        SrsBulkCardActionResultDto: {
            operationId?: string | null;
            action?: string | null;
            /** Format: int32 */
            requestedCount?: number;
            /** Format: int32 */
            affectedCount?: number;
            /** Format: int32 */
            skippedCount?: number;
            affectedCardIds?: number[] | null;
            skipped?: components["schemas"]["SrsBulkSkippedCardDto"][] | null;
            canUndo?: boolean;
            replayed?: boolean;
        };
        SrsBulkSkippedCardDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            term?: string | null;
            reason?: string | null;
        };
        SrsBulkUndoConflictDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            term?: string | null;
            reason?: string | null;
            message?: string | null;
        };
        SrsBulkUndoResultDto: {
            operationId?: string | null;
            action?: string | null;
            /** Format: int32 */
            undoneCount?: number;
            /** Format: int32 */
            conflictCount?: number;
            undoneCardIds?: number[] | null;
            conflicts?: components["schemas"]["SrsBulkUndoConflictDto"][] | null;
            alreadyUndone?: boolean;
        };
        SrsCalendarHeatmapDto: {
            /** Format: int32 */
            selectedYear?: number | null;
            availableYears?: number[] | null;
            /** Format: int32 */
            currentStreak?: number;
            /** Format: int32 */
            longestStreak?: number;
            /** Format: double */
            dailyAverage?: number;
            /** Format: double */
            percentDaysLearned?: number;
            days?: components["schemas"]["SrsHeatmapDayDto"][] | null;
        };
        SrsCardAdditionalExampleDto: {
            sentence?: string | null;
            /** Format: int32 */
            textId?: number | null;
        };
        SrsCardContentDto: {
            translation?: string | null;
            /** Format: int32 */
            selectedExamplePhraseId?: number | null;
            /** Format: int32 */
            primaryExamplePhraseId?: number | null;
            phrases?: components["schemas"]["SrsPhraseDto"][] | null;
            /** Format: int32 */
            unknownWordsInPhrase?: number;
            clozeSentence?: string | null;
        };
        SrsCardContentUpdateDto: {
            translation?: string | null;
            expectedTranslation?: string | null;
            example?: components["schemas"]["SrsCardExampleSelectionDto"];
            expectedExample?: components["schemas"]["SrsCardExampleBaselineDto"];
            additionalExamples?: components["schemas"]["SrsCardAdditionalExampleDto"][] | null;
        };
        SrsCardCountsDto: {
            /** Format: int32 */
            new?: number;
            /** Format: int32 */
            learning?: number;
            /** Format: int32 */
            relearning?: number;
            /** Format: int32 */
            young?: number;
            /** Format: int32 */
            mature?: number;
            /** Format: int32 */
            buried?: number;
            /** Format: int32 */
            suspendedManual?: number;
            /** Format: int32 */
            suspendedLeech?: number;
            /** Format: int32 */
            suspendedByStatus?: number;
            /** Format: int32 */
            totalActive?: number;
            /** Format: int32 */
            totalAll?: number;
        };
        SrsCardExampleBaselineDto: {
            /** Format: int32 */
            selectedExamplePhraseId?: number | null;
            exampleSentenceDisabled?: boolean;
        };
        SrsCardExampleGenerationDto: {
            translation?: string | null;
        };
        SrsCardExampleOptionsDto: {
            translation?: string | null;
            /** Format: int32 */
            selectedExamplePhraseId?: number | null;
            exampleSentenceDisabled?: boolean;
            saved?: components["schemas"]["SrsPhraseDto"][] | null;
            sources?: components["schemas"]["SrsExampleSuggestionDto"][] | null;
        };
        SrsCardExampleSelectionDto: {
            /** Format: int32 */
            phraseId?: number | null;
            sentence?: string | null;
            /** Format: int32 */
            textId?: number | null;
        };
        SrsCardInfoDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            schedulingRevision?: number;
            /** Format: int32 */
            latestReviewLogId?: number | null;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            /** Format: int32 */
            wordStatus?: number;
            state?: string | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            firstReviewedAt?: string | null;
            /** Format: date-time */
            lastReviewedAt?: string | null;
            /** Format: date-time */
            nextReviewAt?: string;
            /** Format: int32 */
            interval?: number;
            /** Format: int32 */
            repetitions?: number;
            /** Format: int32 */
            lapses?: number;
            /** Format: double */
            stability?: number | null;
            /** Format: double */
            difficulty?: number | null;
            /** Format: double */
            retrievability?: number | null;
            isRemoved?: boolean;
            isSuspended?: boolean;
            suspendReason?: string | null;
            /** Format: date-time */
            buriedUntil?: string | null;
            /** Format: int32 */
            flag?: number;
            tags?: string | null;
            /** Format: int32 */
            phraseCount?: number;
            /** Format: int64 */
            totalReviewDurationMs?: number;
            /** Format: int32 */
            timedReviewCount?: number;
            /** Format: double */
            avgReviewDurationMs?: number | null;
            /** Format: int32 */
            totalLogCount?: number;
            history?: components["schemas"]["SrsCardReviewHistoryEntryDto"][] | null;
        };
        SrsCardPatchDto: {
            /** Format: int32 */
            flag?: number | null;
            tags?: string | null;
            addTags?: string[] | null;
            removeTags?: string[] | null;
        };
        SrsCardPatchResultDto: {
            /** Format: int32 */
            flag?: number;
            tags?: string | null;
            isLeech?: boolean;
        };
        SrsCardPreviewDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            languageId?: number;
            languageCode?: string | null;
            characterSubstitutions?: string | null;
            cardType?: string | null;
            exampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            exampleSentenceDisabled?: boolean;
            /** Format: int32 */
            selectedExamplePhraseId?: number | null;
            /** Format: int32 */
            primaryExamplePhraseId?: number | null;
            primaryExample?: components["schemas"]["SrsPhraseDto"];
            phrases?: components["schemas"]["SrsPhraseDto"][] | null;
            clozeSentence?: string | null;
            fallsBackToTranslation?: boolean;
        };
        SrsCardPreviewRequestDto: {
            translation?: string | null;
            example?: components["schemas"]["SrsCardExampleSelectionDto"];
            additionalExamples?: components["schemas"]["SrsCardAdditionalExampleDto"][] | null;
        };
        SrsCardReviewHistoryEntryDto: {
            /** Format: int32 */
            srsReviewLogId?: number;
            /** Format: date-time */
            reviewedAt?: string;
            /** Format: date */
            studyDay?: string | null;
            /** Format: int32 */
            grade?: number;
            /** Format: int32 */
            kind?: number;
            /** Format: int32 */
            oldInterval?: number;
            /** Format: int32 */
            newInterval?: number | null;
            /** Format: double */
            oldStability?: number | null;
            /** Format: double */
            oldDifficulty?: number | null;
            /** Format: int32 */
            durationMs?: number | null;
            /** Format: int32 */
            wordStatusBefore?: number | null;
            /** Format: int32 */
            wordStatusAfter?: number | null;
        };
        SrsCardTranslationGenerationDto: {
            sentenceContext?: string | null;
            dictionarySenses?: components["schemas"]["SrsDictionarySenseDto"][] | null;
        };
        SrsCreateDeckCardDto: {
            /** Format: int32 */
            wordId?: number | null;
            /** Format: int32 */
            deckId?: number | null;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            wordStatus?: number | null;
            exampleSentence?: string | null;
            tags?: string[] | null;
        };
        SrsCreateDeckCardResultDto: {
            created?: boolean;
            alreadyExisted?: boolean;
            wordCreated?: boolean;
            card?: components["schemas"]["SrsDeckCardRowDto"];
        };
        SrsDeckCardRowDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            deckId?: number;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            wordStatus?: number;
            stage?: string | null;
            isDue?: boolean;
            isBuried?: boolean;
            isRemoved?: boolean;
            isSuspended?: boolean;
            suspendReason?: string | null;
            /** Format: date-time */
            buriedUntil?: string | null;
            /** Format: date-time */
            nextReviewAt?: string;
            /** Format: date-time */
            createdAt?: string;
            /** Format: int32 */
            interval?: number;
            /** Format: int32 */
            flag?: number;
            tags?: string | null;
            isLeech?: boolean;
            exampleSentenceDisabled?: boolean;
            /** Format: int32 */
            savedExampleCount?: number;
        };
        SrsDeckCardsPageDto: {
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            languageCode?: string | null;
            /** Format: int32 */
            deckTotalCards?: number;
            /** Format: int32 */
            dueCount?: number;
            /** Format: int32 */
            availableTodayCount?: number;
            /** Format: int32 */
            totalCount?: number;
            /** Format: int32 */
            page?: number;
            /** Format: int32 */
            pageSize?: number;
            /** Format: int32 */
            totalPages?: number;
            availableTags?: string[] | null;
            items?: components["schemas"]["SrsDeckCardRowDto"][] | null;
        };
        SrsDeckPracticeDto: {
            cardType?: string | null;
            cards?: components["schemas"]["SrsDueCardDto"][] | null;
        };
        SrsDeckPracticeRequest: {
            /** Format: int32 */
            deckId?: number | null;
            filters: components["schemas"]["SrsDeckSearchFilters"];
        };
        SrsDeckSavedTermDto: {
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            wordStatus?: number;
            /** Format: int32 */
            srsCardReviewId?: number | null;
            cardIsRemoved?: boolean;
            isIgnored?: boolean;
        };
        SrsDeckSavedTermsPageDto: {
            /** Format: int32 */
            languageId?: number;
            /** Format: int32 */
            totalCount?: number;
            /** Format: int32 */
            page?: number;
            /** Format: int32 */
            pageSize?: number;
            /** Format: int32 */
            totalPages?: number;
            items?: components["schemas"]["SrsDeckSavedTermDto"][] | null;
        };
        SrsDeckSearchFilters: {
            search?: string | null;
            stage?: string | null;
            availability?: string | null;
            tags?: string | null;
            flag?: string | null;
            leech?: boolean;
            missingTranslation?: boolean;
            exampleState?: string | null;
            sortBy?: string | null;
        };
        SrsDeckSettingsDto: {
            /** Format: date */
            studyDay?: string;
            /** Format: int32 */
            defaultMaxNewCards?: number;
            /** Format: int32 */
            defaultMaxReviews?: number;
            defaultNewCardsIgnoreReviewLimit?: boolean;
            defaultExampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            /** Format: int32 */
            maxNewCards?: number | null;
            /** Format: int32 */
            maxReviews?: number | null;
            newCardsIgnoreReviewLimit?: boolean | null;
            exampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            /** Format: int32 */
            todayMaxNewCards?: number | null;
            /** Format: int32 */
            todayMaxReviews?: number | null;
        };
        SrsDeckSettingsUpdateDto: {
            /** Format: int32 */
            maxNewCards?: number | null;
            /** Format: int32 */
            maxReviews?: number | null;
            newCardsIgnoreReviewLimit?: boolean | null;
            exampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            /** Format: int32 */
            todayMaxNewCards?: number | null;
            /** Format: int32 */
            todayMaxReviews?: number | null;
            /** Format: date */
            studyDay?: string | null;
        };
        SrsDeckSummaryDto: {
            /** Format: int32 */
            languageId?: number;
            languageName?: string | null;
            languageCode?: string | null;
            /** Format: int32 */
            totalCards?: number;
            /** Format: int32 */
            dueCount?: number;
            /** Format: int32 */
            availableTodayCount?: number;
        };
        SrsDetailedStatsDto: {
            todayDate?: string | null;
            range?: string | null;
            /** Format: int32 */
            dayStartHour?: number;
            /** Format: double */
            desiredRetention?: number;
            today?: components["schemas"]["SrsTodaySummaryDto"];
            cardCounts?: components["schemas"]["SrsCardCountsDto"];
            futureDue?: components["schemas"]["SrsFutureDueSectionDto"];
            reviewsHistory?: components["schemas"]["SrsReviewsHistorySectionDto"];
            calendarHeatmap?: components["schemas"]["SrsCalendarHeatmapDto"];
            answerButtons?: components["schemas"]["SrsAnswerButtonsDto"];
            trueRetention?: components["schemas"]["SrsTrueRetentionSectionDto"];
            reviewIntervals?: components["schemas"]["SrsIntervalsSectionDto"];
            hourlyBreakdown?: components["schemas"]["SrsHourlyBucketDto"][] | null;
            addedCards?: components["schemas"]["SrsAddedCardsSectionDto"];
            fsrs?: components["schemas"]["SrsFsrsStatsDto"];
            leeches?: components["schemas"]["LeechCardDto"][] | null;
            /** Format: int32 */
            leechThreshold?: number;
            /** Format: int32 */
            cardsMaturedThisWeek?: number;
        };
        SrsDictionarySenseDto: {
            text?: string | null;
            partOfSpeech?: string | null;
        };
        SrsDifficultyHistogramDto: {
            /** Format: int32 */
            measuredCardCount?: number;
            /** Format: int32 */
            unmeasuredCardCount?: number;
            /** Format: double */
            average?: number | null;
            /** Format: double */
            median?: number | null;
            buckets?: components["schemas"]["SrsHistogramBucketDto"][] | null;
        };
        SrsDueCardDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            schedulingRevision?: number;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            wordStatus?: number;
            /** Format: int32 */
            interval?: number;
            /** Format: int32 */
            repetitions?: number;
            isLearning?: boolean;
            /** Format: int32 */
            currentLearningStepIndex?: number;
            hasEverGraduated?: boolean;
            isSuspended?: boolean;
            /** Format: date-time */
            nextReviewAt?: string;
            /** Format: double */
            stability?: number | null;
            /** Format: double */
            difficulty?: number | null;
            /** Format: double */
            retrievability?: number | null;
            /** Format: int32 */
            lapses?: number;
            nextIntervals?: number[] | null;
            /** Format: int32 */
            flag?: number;
            tags?: string | null;
            /** Format: int32 */
            selectedExamplePhraseId?: number | null;
            /** Format: int32 */
            primaryExamplePhraseId?: number | null;
            phrases?: components["schemas"]["SrsPhraseDto"][] | null;
            /** Format: int32 */
            unknownWordsInPhrase?: number;
            exampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            clozeSentence?: string | null;
        };
        SrsEstimatedKnowledgeDto: {
            /** Format: double */
            totalMemorizedCards?: number;
            /** Format: double */
            learningMemorizedCards?: number;
            /** Format: double */
            youngMemorizedCards?: number;
            /** Format: double */
            matureMemorizedCards?: number;
            /** Format: int32 */
            reviewedCardCount?: number;
            /** Format: int32 */
            estimatedCardCount?: number;
            /** Format: double */
            averageRetrievabilityPct?: number | null;
            /** Format: double */
            reviewBurdenPerDay?: number;
            /** Format: double */
            desiredRetention?: number;
            usingCustomWeights?: boolean;
        };
        /** @enum {string} */
        SrsExampleSentenceDisplay: "front" | "answer" | "hidden";
        SrsExampleSuggestionDto: {
            sentence?: string | null;
            /** Format: int32 */
            textId?: number | null;
            textTitle?: string | null;
        };
        SrsForecastDto: {
            date?: string | null;
            /** Format: int32 */
            count?: number;
            /** Format: int32 */
            overdueCount?: number;
            /** Format: int32 */
            learningCount?: number;
            /** Format: int32 */
            youngCount?: number;
            /** Format: int32 */
            matureCount?: number;
            /** Format: int32 */
            cumulativeCount?: number;
        };
        SrsFsrsStatsDto: {
            estimatedKnowledge?: components["schemas"]["SrsEstimatedKnowledgeDto"];
            difficulty?: components["schemas"]["SrsDifficultyHistogramDto"];
            stability?: components["schemas"]["SrsStabilityHistogramDto"];
            retrievability?: components["schemas"]["SrsRetrievabilityHistogramDto"];
        };
        SrsFutureDueSectionDto: {
            /** Format: int32 */
            horizonDays?: number;
            /** Format: double */
            averagePerDay?: number;
            /** Format: int32 */
            dueTomorrow?: number;
            /** Format: int32 */
            overdueTotal?: number;
            /** Format: int32 */
            dueBeyondHorizonCount?: number;
            days?: components["schemas"]["SrsForecastDto"][] | null;
        };
        SrsHeatmapDayDto: {
            date?: string | null;
            /** Format: int32 */
            reviewCount?: number;
            /** Format: int64 */
            durationMs?: number;
        };
        SrsHeatmapDto: {
            date?: string | null;
            /** Format: int32 */
            reviewCount?: number;
        };
        SrsHistogramBucketDto: {
            label?: string | null;
            /** Format: int32 */
            count?: number;
            isMature?: boolean;
        };
        SrsHourlyBucketDto: {
            /** Format: int32 */
            hour?: number;
            /** Format: int32 */
            graduatedReviews?: number;
            /** Format: int32 */
            passedReviews?: number;
            /** Format: double */
            passRatePct?: number | null;
            /** Format: int32 */
            allReviews?: number;
        };
        SrsIntervalsSectionDto: {
            /** Format: int32 */
            graduatedCardCount?: number;
            /** Format: double */
            averageDays?: number;
            /** Format: double */
            medianDays?: number;
            /** Format: double */
            p95Days?: number;
            /** Format: int32 */
            maxDays?: number;
            buckets?: components["schemas"]["SrsHistogramBucketDto"][] | null;
        };
        SrsMicroContextDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            schedulingRevision?: number;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            context?: string | null;
            usedForm?: string | null;
            /** Format: int32 */
            wordStatus?: number;
        };
        SrsMineDto: {
            /** Format: int32 */
            wordId: number;
            sentence: string;
            /** Format: int32 */
            textId?: number | null;
            textTitle?: string | null;
        };
        SrsNamedDeckDto: {
            /** Format: int32 */
            deckId?: number;
            name?: string | null;
            /** Format: int32 */
            totalCards?: number;
        };
        SrsNamedDeckNameDto: {
            name: string;
        };
        SrsPhraseDto: {
            /** Format: int32 */
            srsPhraseId?: number;
            sentence?: string | null;
            textTitle?: string | null;
            /** Format: date-time */
            createdAt?: string;
        };
        SrsPortableCardDto: {
            sourceId: string;
            term: string;
            translation?: string | null;
            /** Format: int32 */
            flag?: number;
            tags: string[];
            examplesDisabled?: boolean;
            examples: components["schemas"]["SrsPortableExampleDto"][];
            progress?: components["schemas"]["SrsPortableProgressDto"];
        };
        SrsPortableDeckDto: {
            /** Format: int32 */
            version?: number;
            name?: string | null;
            languageCode: string;
            cards: components["schemas"]["SrsPortableCardDto"][];
        };
        SrsPortableExampleDto: {
            sentence?: string | null;
            sourceTitle?: string | null;
            /** Format: date-time */
            createdAt?: string;
            selected?: boolean;
        };
        SrsPortableImportDto: {
            package: components["schemas"]["SrsPortableDeckDto"];
            /** Format: int32 */
            deckId?: number | null;
            restoreProgress?: boolean;
        };
        SrsPortableImportItemDto: {
            term?: string | null;
            outcome?: string | null;
            restoresProgress?: boolean;
        };
        SrsPortableImportResultDto: {
            /** Format: int32 */
            additions?: number;
            /** Format: int32 */
            skipped?: number;
            items?: components["schemas"]["SrsPortableImportItemDto"][] | null;
        };
        SrsPortableProgressDto: {
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            dueAt?: string;
            /** Format: date-time */
            lastReviewedAt?: string | null;
            /** Format: int32 */
            interval?: number;
            /** Format: int32 */
            repetitions?: number;
            /** Format: int32 */
            lapses?: number;
            /** Format: double */
            stability?: number | null;
            /** Format: double */
            difficulty?: number | null;
            isLearning?: boolean;
            /** Format: int32 */
            learningStep?: number;
            hasGraduated?: boolean;
            history: components["schemas"]["SrsPortableReviewDto"][];
        };
        SrsPortableReviewDto: {
            /** Format: date-time */
            reviewedAt?: string;
            /** Format: int32 */
            grade?: number;
            /** Format: int32 */
            kind?: number;
            /** Format: int32 */
            durationMs?: number | null;
            /** Format: date */
            studyDay?: string | null;
            /** Format: int32 */
            newInterval?: number | null;
            /** Format: int32 */
            oldInterval?: number;
            wasLearning?: boolean;
            hadGraduated?: boolean;
            /** Format: date-time */
            previousReviewAt?: string | null;
            /** Format: double */
            oldStability?: number | null;
            /** Format: double */
            oldDifficulty?: number | null;
            /** Format: int32 */
            wordStatusBefore?: number | null;
            /** Format: int32 */
            wordStatusAfter?: number | null;
        };
        SrsRetentionTradeoffPointDto: {
            /** Format: double */
            desiredRetention?: number;
            /** Format: double */
            avgDailyReviews?: number;
            /** Format: double */
            endMemorizedCards?: number;
            /** Format: double */
            minutesPerDayEstimate?: number | null;
        };
        SrsRetentionTrendPointDto: {
            date?: string | null;
            label?: string | null;
            /** Format: int32 */
            totalReviews?: number;
            /** Format: int32 */
            passedReviews?: number;
            /** Format: double */
            retentionRatePct?: number | null;
            /** Format: double */
            youngRatePct?: number | null;
            /** Format: double */
            matureRatePct?: number | null;
            /** Format: double */
            rolling7dRatePct?: number | null;
        };
        SrsRetrievabilityHistogramDto: {
            /** Format: int32 */
            cardCount?: number;
            /** Format: int32 */
            estimatedCardCount?: number;
            /** Format: double */
            averagePct?: number | null;
            buckets?: components["schemas"]["SrsHistogramBucketDto"][] | null;
        };
        SrsReviewLogDto: {
            /** Format: int32 */
            srsReviewLogId?: number;
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            grade?: number;
            /** Format: date-time */
            reviewedAt?: string;
        };
        SrsReviewResultDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            srsReviewLogId?: number;
            /** Format: int32 */
            interval?: number;
            /** Format: int32 */
            repetitions?: number;
            /** Format: date-time */
            nextReviewAt?: string;
            isLearning?: boolean;
            /** Format: int32 */
            currentLearningStepIndex?: number;
            hasEverGraduated?: boolean;
            /** Format: double */
            stability?: number | null;
            /** Format: double */
            difficulty?: number | null;
            /** Format: double */
            retrievability?: number | null;
            /** Format: int32 */
            lapses?: number;
            nextIntervals?: number[] | null;
            isSuspended?: boolean;
            wordStatusChange?: components["schemas"]["SrsWordStatusChangeDto"];
            becameLeech?: boolean;
        };
        SrsReviewSubmitDto: {
            /** Format: int32 */
            srsCardReviewId: number;
            /** Format: int32 */
            grade: number;
            /** Format: int32 */
            schedulingRevision?: number | null;
            clientEventId?: string | null;
            /** Format: date-time */
            reviewedAt?: string | null;
            /** Format: int32 */
            durationMs?: number | null;
        };
        SrsReviewsHistoryBucketDto: {
            date?: string | null;
            label?: string | null;
            /** Format: int32 */
            learning?: number;
            /** Format: int32 */
            relearning?: number;
            /** Format: int32 */
            young?: number;
            /** Format: int32 */
            mature?: number;
            /** Format: int32 */
            readingCredit?: number;
            /** Format: int32 */
            total?: number;
            /** Format: int32 */
            cumulative?: number;
            /** Format: int64 */
            durationMs?: number;
            /** Format: int32 */
            timedCount?: number;
        };
        SrsReviewsHistorySectionDto: {
            bucketType?: string | null;
            /** Format: int32 */
            daysStudied?: number;
            /** Format: int32 */
            totalDays?: number;
            /** Format: double */
            percentDaysStudied?: number;
            /** Format: int32 */
            totalReviews?: number;
            /** Format: double */
            avgPerCalendarDay?: number;
            /** Format: double */
            avgPerStudyDay?: number;
            /** Format: int64 */
            totalDurationMs?: number;
            /** Format: int32 */
            timedReviewsCount?: number;
            /** Format: double */
            avgDurationPerStudyDayMs?: number | null;
            /** Format: double */
            avgMsPerTimedReview?: number | null;
            buckets?: components["schemas"]["SrsReviewsHistoryBucketDto"][] | null;
        };
        SrsSaveSearchDto: {
            name: string;
            /** Format: int32 */
            deckId?: number | null;
            filters: components["schemas"]["SrsDeckSearchFilters"];
        };
        SrsSavedSearchDto: {
            /** Format: int32 */
            searchId?: number;
            name?: string | null;
            /** Format: int32 */
            deckId?: number | null;
            filters?: components["schemas"]["SrsDeckSearchFilters"];
        };
        SrsScheduleRepairDto: {
            action: string;
            /** Format: date */
            dueDate?: string | null;
            /** Format: int32 */
            dueTimezoneOffsetMinutes?: number | null;
            /** Format: int32 */
            expectedSchedulingRevision?: number;
            /** Format: int32 */
            expectedLatestReviewLogId?: number | null;
            /** Format: date-time */
            expectedNextReviewAt?: string;
            /** Format: date-time */
            expectedLastReviewedAt?: string | null;
        };
        SrsSimulationDayDto: {
            /** Format: int32 */
            dayIndex?: number;
            date?: string | null;
            /** Format: int32 */
            reviews?: number;
            /** Format: int32 */
            newCards?: number;
            /** Format: double */
            memorizedCards?: number;
        };
        SrsSimulationRequestDto: {
            /** Format: int32 */
            languageId?: number | null;
            /** Format: int32 */
            days?: number;
            /** Format: double */
            desiredRetention?: number;
            /** Format: int32 */
            newCardsPerDay?: number;
            /** Format: int32 */
            maxReviewsPerDay?: number;
            unlimitedNewCards?: boolean;
            includeTradeoffCurve?: boolean;
            /** Format: int32 */
            timezoneOffsetMinutes?: number;
        };
        SrsSimulationResultDto: {
            dailyProjection?: components["schemas"]["SrsSimulationDayDto"][] | null;
            /** Format: double */
            averageDailyReviews?: number;
            /** Format: int32 */
            peakDailyReviews?: number;
            /** Format: double */
            endMemorizedCards?: number;
            /** Format: double */
            minutesPerDayEstimate?: number | null;
            wasSampled?: boolean;
            usedEmpiricalGrades?: boolean;
            tradeoffCurve?: components["schemas"]["SrsRetentionTradeoffPointDto"][] | null;
        };
        SrsStabilityHistogramDto: {
            /** Format: int32 */
            measuredCardCount?: number;
            /** Format: int32 */
            unmeasuredCardCount?: number;
            /** Format: double */
            averageDays?: number | null;
            /** Format: double */
            medianDays?: number | null;
            buckets?: components["schemas"]["SrsHistogramBucketDto"][] | null;
        };
        SrsStatsDto: {
            /** Format: int32 */
            dueCount?: number;
            /** Format: int32 */
            reviewableCount?: number;
            /** Format: int32 */
            dueLearningCount?: number;
            /** Format: int32 */
            dueReviewCount?: number;
            /** Format: int32 */
            dueNewCount?: number;
            /** Format: int32 */
            reviewableReviewCount?: number;
            /** Format: int32 */
            reviewableNewCount?: number;
            newCardsPausedByReviewLimit?: boolean;
            /** Format: int32 */
            totalCards?: number;
            /** Format: int32 */
            newCards?: number;
            /** Format: int32 */
            learningCards?: number;
            /** Format: int32 */
            youngCards?: number;
            /** Format: int32 */
            matureCards?: number;
            /** Format: int32 */
            totalPhrases?: number;
            /** Format: int32 */
            reviewedToday?: number;
            /** Format: int32 */
            maxNewCards?: number;
            /** Format: int32 */
            maxReviews?: number;
            /** Format: int32 */
            studiedNewCardsToday?: number;
            /** Format: int32 */
            studiedReviewsToday?: number;
            /** Format: int32 */
            currentStreak?: number;
            /** Format: int32 */
            longestStreak?: number;
            /** Format: double */
            retentionRate?: number;
            /** Format: int32 */
            suspendedCards?: number;
            /** Format: int32 */
            statusSuspendedCards?: number;
            /** Format: int32 */
            buriedCards?: number;
            /** Format: double */
            desiredRetention?: number;
            /** Format: int32 */
            reviewsTodayCount?: number;
            /** Format: int64 */
            todayDurationMs?: number;
            /** Format: int32 */
            todayTimedReviewsCount?: number;
            /** Format: double */
            avgReviewDurationMs30d?: number | null;
            /** Format: int32 */
            timedReviewsCount30d?: number;
        };
        SrsStoryGenerateRequest: {
            /** Format: int32 */
            languageId: number;
            /** Format: int32 */
            maxWords?: number;
            status?: string | null;
            cardType?: string | null;
        };
        SrsStoryGenerateResponse: {
            microContexts?: components["schemas"]["SrsMicroContextDto"][] | null;
            /** Format: int32 */
            textId?: number;
            languageCode?: string | null;
            /** Format: int32 */
            remainingNewBudget?: number;
            /** Format: int32 */
            remainingReviewBudget?: number;
        };
        SrsStoryListDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            languageName?: string | null;
            /** Format: date-time */
            createdAt?: string;
            contentPreview?: string | null;
        };
        SrsSuspendRequestDto: {
            replaceNew?: boolean;
            /** Format: int32 */
            deckId?: number | null;
            status?: string | null;
            onlyOneTarget?: boolean;
            excludeCardIds?: number[] | null;
        };
        SrsSuspendResultDto: {
            message?: string | null;
            replacementCard?: components["schemas"]["SrsDueCardDto"];
        };
        SrsSuspendedCardDto: {
            /** Format: int32 */
            srsCardReviewId?: number;
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            translation?: string | null;
            /** Format: int32 */
            wordStatus?: number;
            suspendReason?: string | null;
            /** Format: int32 */
            lapses?: number;
        };
        SrsTodaySummaryDto: {
            /** Format: int32 */
            reviewsCount?: number;
            /** Format: int32 */
            uniqueCardsCount?: number;
            /** Format: int32 */
            learnReviews?: number;
            /** Format: int32 */
            relearnReviews?: number;
            /** Format: int32 */
            youngReviews?: number;
            /** Format: int32 */
            matureReviews?: number;
            /** Format: int32 */
            passedGraduated?: number;
            /** Format: int32 */
            failedGraduated?: number;
            /** Format: double */
            trueRetentionPct?: number | null;
            /** Format: int32 */
            cardsMaturedToday?: number;
            /** Format: int64 */
            totalDurationMs?: number;
            /** Format: int32 */
            timedReviewsCount?: number;
            /** Format: double */
            avgDurationMs?: number | null;
        };
        SrsTrueRetentionRowDto: {
            periodKey?: string | null;
            label?: string | null;
            /** Format: int32 */
            youngPassed?: number;
            /** Format: int32 */
            youngTotal?: number;
            /** Format: double */
            youngRatePct?: number | null;
            /** Format: int32 */
            maturePassed?: number;
            /** Format: int32 */
            matureTotal?: number;
            /** Format: double */
            matureRatePct?: number | null;
            /** Format: int32 */
            totalPassed?: number;
            /** Format: int32 */
            totalTotal?: number;
            /** Format: double */
            totalRatePct?: number | null;
        };
        SrsTrueRetentionSectionDto: {
            /** Format: double */
            targetRetentionPct?: number;
            periods?: components["schemas"]["SrsTrueRetentionRowDto"][] | null;
            trend?: components["schemas"]["SrsRetentionTrendPointDto"][] | null;
            byWordStatus?: components["schemas"]["RetentionByStatusDto"][] | null;
        };
        SrsUndoDto: {
            /** Format: int32 */
            srsReviewLogId?: number | null;
            clientEventId?: string | null;
        };
        SrsWordStatusChangeDto: {
            /** Format: int32 */
            from?: number;
            /** Format: int32 */
            to?: number;
        };
        StoryGenerationRequest: {
            prompt: string;
            language: string;
            level: string;
            /** Format: int32 */
            maxLength?: number;
        };
        StoryGenerationResponse: {
            generatedStory?: string | null;
        };
        SummarizationRequest: {
            text: string;
            sourceLanguageCode: string;
            targetLanguageCode: string;
            /** Format: int32 */
            maxSummaryWords?: number | null;
        };
        SummarizationResponse: {
            originalText?: string | null;
            summaryText?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        Tag: {
            /** Format: int32 */
            tagId?: number;
            /** Format: uuid */
            userId?: string;
            normalizedName: string;
            name: string;
            bookTags?: components["schemas"]["BookTag"][] | null;
        };
        TagDto: {
            /** Format: int32 */
            tagId?: number;
            name?: string | null;
        };
        TermSentenceDto: {
            /** Format: int32 */
            textId?: number | null;
            textTitle?: string | null;
            sentence?: string | null;
        };
        TermSourceDto: {
            /** Format: int32 */
            textId?: number | null;
            textTitle?: string | null;
        };
        TermsImportRequest: {
            /** Format: uuid */
            operationId?: string;
            /** Format: int32 */
            languageId?: number;
            rows?: components["schemas"]["ImportTerm"][] | null;
            updateDefinitions?: boolean;
            updateLevels?: boolean;
            preview?: string | null;
        };
        TermsImportSummary: {
            preview?: string | null;
            /** Format: int32 */
            added?: number;
            /** Format: int32 */
            updated?: number;
            /** Format: int32 */
            skipped?: number;
            /** Format: int32 */
            definitions?: number;
            /** Format: int32 */
            levels?: number;
            /** Format: int32 */
            newCards?: number;
            /** Format: int32 */
            changedCards?: number;
        };
        Text: {
            /** Format: int32 */
            textId?: number;
            title: string;
            content: string;
            structuredContent?: string | null;
            segmentationProfile?: string | null;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            lastAccessedAt?: string | null;
            /** Format: int32 */
            partNumber?: number | null;
            tag?: string | null;
            /** Format: uuid */
            userId?: string;
            /** Format: int32 */
            languageId?: number;
            /** Format: int32 */
            bookId?: number | null;
            /** Format: int32 */
            folderId?: number | null;
            /** Format: int32 */
            sortOrder?: number;
            /** Format: int32 */
            newsFeedId?: number | null;
            sourceUrl?: string | null;
            imagePath?: string | null;
            user?: components["schemas"]["User"];
            language?: components["schemas"]["Language"];
            book?: components["schemas"]["Book"];
            folder?: components["schemas"]["Folder"];
            newsFeed?: components["schemas"]["NewsFeed"];
            textWords?: components["schemas"]["TextWord"][] | null;
            isAudioLesson?: boolean;
            audioFilePath?: string | null;
            srtContent?: string | null;
            isFinished?: boolean;
            /** Format: date-time */
            lastCompletedAt?: string | null;
            wordLinkingStatus?: string | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            /** Format: int32 */
            wordLinkingTokenizerVersion?: number | null;
        };
        TextBookmarksDto: {
            /** Format: int32 */
            textId?: number;
            sentenceIndices?: number[] | null;
            /** Format: int32 */
            lastSentenceIndex?: number | null;
        };
        TextDetailDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            content?: string | null;
            segmentationProfile?: string | null;
            languageName?: string | null;
            languageCode?: string | null;
            /** Format: int32 */
            languageId?: number;
            readonly studyRevision?: string | null;
            /** Format: int32 */
            bookId?: number | null;
            /** Format: int32 */
            folderId?: number | null;
            bookTitle?: string | null;
            /** Format: date-time */
            createdAt?: string;
            isAudioLesson?: boolean;
            audioFilePath?: string | null;
            tag?: string | null;
            srtContent?: string | null;
            hasSrtContent?: boolean;
            wordLinkingStatus?: string | null;
            structuredContent?: components["schemas"]["ReaderContentBlock"][] | null;
            words?: components["schemas"]["WordDto"][] | null;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
        };
        TextDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            languageName?: string | null;
            /** Format: date-time */
            createdAt?: string;
            tag?: string | null;
            isAudioLesson?: boolean;
            /** Format: int32 */
            bookId?: number | null;
            bookTitle?: string | null;
            /** Format: int32 */
            partNumber?: number | null;
            bookIsFinished?: boolean;
            isFinished?: boolean;
            /** Format: double */
            audioProgress?: number | null;
            /** Format: int32 */
            folderId?: number | null;
            /** Format: int32 */
            sortOrder?: number;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            wordLinkingStatus?: string | null;
            hasNoCountableWords?: boolean;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
        };
        TextPartDto: {
            /** Format: int32 */
            textId?: number;
            title?: string | null;
            /** Format: int32 */
            partNumber?: number;
            /** Format: date-time */
            createdAt?: string;
            isFinished?: boolean;
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: date-time */
            statsUpdatedAt?: string | null;
            /** Format: int32 */
            readonly unknownWords?: number;
            /** Format: double */
            readonly unknownWordPercentage?: number | null;
        };
        TextStatsDto: {
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: double */
            completionPercentage?: number;
        };
        TextWord: {
            /** Format: int32 */
            textWordId?: number;
            /** Format: int32 */
            textId?: number;
            /** Format: int32 */
            wordId?: number;
            /** Format: int32 */
            occurrenceCount?: number;
            /** Format: date-time */
            createdAt?: string;
            text?: components["schemas"]["Text"];
            word?: components["schemas"]["Word"];
        };
        TranslationRequest: {
            text?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
            sentenceContext?: string | null;
        };
        TranslationResponse: {
            originalText?: string | null;
            translatedText?: string | null;
            sourceLanguageCode?: string | null;
            targetLanguageCode?: string | null;
        };
        UndoBookFinishRequest: {
            /** Format: date-time */
            finishedAt: string;
        };
        UpdateAudioLessonProgressRequest: {
            /** Format: int32 */
            textId: number;
            /** Format: double */
            currentPosition?: number | null;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
        };
        UpdateAudiobookProgressDto: {
            /** Format: int32 */
            currentAudiobookTrackId?: number | null;
            /** Format: double */
            currentAudiobookPosition?: number | null;
        };
        UpdateAudiobookProgressRequest: {
            /** Format: int32 */
            bookId: number;
            /** Format: int32 */
            currentAudiobookTrackId?: number | null;
            /** Format: double */
            currentAudiobookPosition?: number | null;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
        };
        UpdateBookDto: {
            title: string;
            description?: string | null;
            tags?: string[] | null;
        };
        UpdateFolderDto: {
            name?: string | null;
            color?: string | null;
            /** Format: int32 */
            parentFolderId?: number | null;
        };
        UpdateGoalDto: {
            goalType?: components["schemas"]["GoalType"];
            mode?: components["schemas"]["GoalMode"];
            recurrence?: components["schemas"]["GoalRecurrence"];
            /** Format: int32 */
            languageId?: number | null;
            /** Format: int64 */
            targetValue?: number | null;
            /** Format: date */
            deadline?: string | null;
            clearDeadline?: boolean | null;
            title?: string | null;
        };
        UpdateLastReadDto: {
            /** Format: int32 */
            textId: number;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
        };
        UpdateNewsFeedDto: {
            enabled?: boolean | null;
            /** Format: int32 */
            languageId?: number | null;
        };
        UpdateTextDto: {
            /** Format: int32 */
            textId: number;
            title: string;
            content: string;
            /** Format: int32 */
            languageId?: number | null;
            tag?: string | null;
        };
        UpdateUserSettingsDto: {
            theme?: string | null;
            /** Format: int32 */
            textSize?: number | null;
            textFont?: string | null;
            readingUiMode?: string | null;
            /** Format: int32 */
            readerContentWidth?: number | null;
            readingDensity?: string | null;
            /** Format: double */
            lineSpacing?: number | null;
            /** Format: double */
            paragraphSpacing?: number | null;
            showWordInfoPanel?: boolean | null;
            tooltipOnlyForSavedWords?: boolean | null;
            readerParagraphIndent?: boolean | null;
            readerTextAlignment?: string | null;
            /** Format: int32 */
            leftPanelWidth?: number | null;
            autoTranslateWords?: boolean | null;
            autoTranslateOnOpen?: boolean | null;
            /** Format: int32 */
            autoTranslateWordStatus?: number | null;
            pauseOnWordClick?: boolean | null;
            highlightKnownWords?: boolean | null;
            readerCharacterShortcutsEnabled?: boolean | null;
            readerStatusMarkersEnabled?: boolean | null;
            sentenceMode?: boolean | null;
            /** Format: int32 */
            sentenceAudioRepeats?: number | null;
            sentenceTtsEnabled?: boolean | null;
            /** Format: double */
            sentenceTtsRate?: number | null;
            /** Format: int32 */
            defaultLanguageId?: number | null;
            translationTargetLanguageCode?: string | null;
            wordTranslationProvider?: string | null;
            wiktionaryRichDisplay?: boolean | null;
            wiktionaryAccessToken?: string | null;
            azureTranslatorKey?: string | null;
            azureTranslatorRegion?: string | null;
            googleTranslateApiKey?: string | null;
            deepLApiKey?: string | null;
            autoAdvanceToNextLesson?: boolean | null;
            autoAdvanceAudiobookTracks?: boolean | null;
            autoMoveFinishedLessons?: boolean | null;
            showProgressStats?: boolean | null;
            showDesktopLessonControls?: boolean | null;
            discordWeeklyReportEnabled?: boolean | null;
            discordWebhookUrl?: string | null;
            discordWeeklyReportDayOfWeek?: string | null;
            /** Format: int32 */
            discordWeeklyReportHourLocal?: number | null;
            /** Format: int32 */
            discordTimezoneOffsetMinutes?: number | null;
            hardcoverSyncEnabled?: boolean | null;
            hardcoverApiToken?: string | null;
            clearHardcoverApiToken?: boolean | null;
            newsImportEnabled?: boolean | null;
            /** Format: int32 */
            newsArticlesPerFeedPerDay?: number | null;
            /** Format: int32 */
            newsDeleteUnreadAfterDays?: number | null;
            aiProvider?: string | null;
            aiProviders?: {
                [key: string]: components["schemas"]["AiProviderConfigDto"];
            } | null;
            aiApiKeys?: {
                [key: string]: string | null;
            } | null;
            openRouterReasoningEnabled?: boolean | null;
            openRouterReasoningEffort?: string | null;
            openRouterStoryReasoningEnabled?: boolean | null;
            openRouterStoryReasoningEffort?: string | null;
            customTranslationPrompt?: string | null;
            customExplanationPrompt?: string | null;
            customStoryPrompt?: string | null;
            customSummarizationPrompt?: string | null;
            /** Format: int32 */
            srsMaxNewCards?: number | null;
            /** Format: int32 */
            srsMaxReviews?: number | null;
            srsReviewOrder?: string | null;
            srsNewCardOrder?: string | null;
            srsNewCardsIgnoreReviewLimit?: boolean | null;
            srsLearningStepMinutes?: string | null;
            /** Format: int32 */
            srsMaxIntervalDays?: number | null;
            /** Format: int32 */
            srsLapseMinimumIntervalDays?: number | null;
            srsCardType?: string | null;
            srsAutoCaptureExampleSentence?: boolean | null;
            srsExampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            srsRelearningStepMinutes?: string | null;
            /** Format: double */
            srsDesiredRetention?: number | null;
            /** Format: int32 */
            srsDayStartHour?: number | null;
            srsFsrsWeights?: string | null;
            srsAutoCreateCards?: string | null;
            srsStatusSyncMode?: string | null;
            /** Format: int32 */
            srsStatusLevel3Days?: number | null;
            /** Format: int32 */
            srsStatusLevel4Days?: number | null;
            /** Format: int32 */
            srsAutoKnownDays?: number | null;
            srsKnownCardAction?: string | null;
            /** Format: int32 */
            srsLeechThreshold?: number | null;
            srsLeechAction?: string | null;
        };
        UpdateWordDto: {
            translationOnly?: boolean;
            /** Format: date-time */
            statusUpdatedAt?: string | null;
            /** Format: int32 */
            status: number;
            translation?: string | null;
            /** Format: int32 */
            textId?: number | null;
            sentence?: string | null;
            /** Format: date-time */
            clientUpdatedAt?: string | null;
            /** Format: date-time */
            translationUpdatedAt?: string | null;
            expectedRevision?: string | null;
        };
        User: {
            /** Format: uuid */
            id?: string;
            userName?: string | null;
            normalizedUserName?: string | null;
            email?: string | null;
            normalizedEmail?: string | null;
            emailConfirmed?: boolean;
            passwordHash?: string | null;
            securityStamp?: string | null;
            concurrencyStamp?: string | null;
            phoneNumber?: string | null;
            phoneNumberConfirmed?: boolean;
            twoFactorEnabled?: boolean;
            /** Format: date-time */
            lockoutEnd?: string | null;
            lockoutEnabled?: boolean;
            /** Format: int32 */
            accessFailedCount?: number;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            lastLogin?: string | null;
            texts?: components["schemas"]["Text"][] | null;
            words?: components["schemas"]["Word"][] | null;
            books?: components["schemas"]["Book"][] | null;
            settings?: components["schemas"]["UserSettings"];
        };
        UserSettings: {
            /** Format: uuid */
            userId?: string;
            theme?: string | null;
            /** Format: int32 */
            textSize?: number;
            textFont?: string | null;
            readingUiMode?: string | null;
            /** Format: int32 */
            readerContentWidth?: number;
            readingDensity?: string | null;
            /** Format: double */
            lineSpacing?: number;
            /** Format: double */
            paragraphSpacing?: number;
            showWordInfoPanel?: boolean;
            tooltipOnlyForSavedWords?: boolean;
            readerParagraphIndent?: boolean;
            readerTextAlignment?: string | null;
            /** Format: int32 */
            leftPanelWidth?: number;
            autoTranslateWords?: boolean;
            autoTranslateOnOpen?: boolean;
            /** Format: int32 */
            autoTranslateWordStatus?: number;
            pauseOnWordClick?: boolean;
            highlightKnownWords?: boolean;
            readerCharacterShortcutsEnabled?: boolean;
            readerStatusMarkersEnabled?: boolean;
            sentenceMode?: boolean;
            /** Format: int32 */
            sentenceAudioRepeats?: number;
            sentenceTtsEnabled?: boolean;
            /** Format: double */
            sentenceTtsRate?: number;
            /** Format: int32 */
            defaultLanguageId?: number;
            translationTargetLanguageCode?: string | null;
            wordTranslationProvider?: string | null;
            wiktionaryRichDisplay?: boolean;
            wiktionaryAccessToken?: string | null;
            azureTranslatorKey?: string | null;
            azureTranslatorRegion?: string | null;
            googleTranslateApiKey?: string | null;
            deepLApiKey?: string | null;
            autoAdvanceToNextLesson?: boolean;
            showProgressStats?: boolean;
            autoMoveFinishedLessons?: boolean;
            showDesktopLessonControls?: boolean;
            /** Format: int32 */
            currentAudiobookTrackId?: number | null;
            /** Format: double */
            currentAudiobookPosition?: number | null;
            autoAdvanceAudiobookTracks?: boolean;
            discordWeeklyReportEnabled?: boolean;
            discordWebhookUrl?: string | null;
            discordWeeklyReportDayOfWeek?: string | null;
            /** Format: int32 */
            discordWeeklyReportHourLocal?: number;
            /** Format: int32 */
            discordTimezoneOffsetMinutes?: number;
            /** Format: date-time */
            discordWeeklyReportLastSentAt?: string | null;
            hardcoverSyncEnabled?: boolean;
            hardcoverApiToken?: string | null;
            /** Format: date-time */
            hardcoverLastSyncAt?: string | null;
            newsImportEnabled?: boolean;
            /** Format: int32 */
            newsArticlesPerFeedPerDay?: number;
            /** Format: int32 */
            newsDeleteUnreadAfterDays?: number;
            aiProvider?: string | null;
            openRouterReasoningEnabled?: boolean;
            openRouterReasoningEffort?: string | null;
            openRouterStoryReasoningEnabled?: boolean;
            openRouterStoryReasoningEffort?: string | null;
            customTranslationPrompt?: string | null;
            customExplanationPrompt?: string | null;
            customStoryPrompt?: string | null;
            customSummarizationPrompt?: string | null;
            /** Format: int32 */
            srsMaxNewCards?: number;
            /** Format: int32 */
            srsMaxReviews?: number;
            srsReviewOrder?: string | null;
            srsNewCardOrder?: string | null;
            srsNewCardsIgnoreReviewLimit?: boolean;
            /** Format: date-time */
            srsDailyStudyDate?: string | null;
            /** Format: int32 */
            srsDailyNewCardsStudied?: number;
            /** Format: int32 */
            srsDailyReviewsStudied?: number;
            srsLearningStepMinutes?: string | null;
            srsRelearningStepMinutes?: string | null;
            /** Format: int32 */
            srsMaxIntervalDays?: number;
            /** Format: int32 */
            srsLapseMinimumIntervalDays?: number;
            /** Format: double */
            srsDesiredRetention?: number;
            /** Format: int32 */
            srsDayStartHour?: number;
            srsFsrsWeights?: string | null;
            srsAutoCreateCards?: string | null;
            srsStatusSyncMode?: string | null;
            /** Format: int32 */
            srsStatusLevel3Days?: number;
            /** Format: int32 */
            srsStatusLevel4Days?: number;
            /** Format: int32 */
            srsAutoKnownDays?: number;
            srsKnownCardAction?: string | null;
            /** Format: int32 */
            srsLeechThreshold?: number;
            srsLeechAction?: string | null;
            /** Format: int32 */
            srsCurrentStreak?: number;
            /** Format: int32 */
            srsLongestStreak?: number;
            srsCardType?: string | null;
            srsAutoCaptureExampleSentence?: boolean;
            srsExampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            updatedAt?: string | null;
            user?: components["schemas"]["User"];
        };
        UserSettingsDto: {
            theme?: string | null;
            /** Format: int32 */
            textSize?: number;
            textFont?: string | null;
            readingUiMode?: string | null;
            /** Format: int32 */
            readerContentWidth?: number;
            readingDensity?: string | null;
            /** Format: double */
            lineSpacing?: number;
            /** Format: double */
            paragraphSpacing?: number;
            showWordInfoPanel?: boolean;
            tooltipOnlyForSavedWords?: boolean;
            readerParagraphIndent?: boolean;
            readerTextAlignment?: string | null;
            /** Format: int32 */
            leftPanelWidth?: number;
            autoTranslateWords?: boolean;
            autoTranslateOnOpen?: boolean;
            /** Format: int32 */
            autoTranslateWordStatus?: number;
            pauseOnWordClick?: boolean;
            highlightKnownWords?: boolean;
            readerCharacterShortcutsEnabled?: boolean;
            readerStatusMarkersEnabled?: boolean;
            sentenceMode?: boolean;
            /** Format: int32 */
            sentenceAudioRepeats?: number;
            sentenceTtsEnabled?: boolean;
            /** Format: double */
            sentenceTtsRate?: number;
            /** Format: int32 */
            defaultLanguageId?: number;
            translationTargetLanguageCode?: string | null;
            wordTranslationProvider?: string | null;
            wiktionaryRichDisplay?: boolean;
            hasWiktionaryAccessToken?: boolean;
            hasAzureTranslatorKey?: boolean;
            azureTranslatorRegion?: string | null;
            hasGoogleTranslateApiKey?: boolean;
            hasDeepLApiKey?: boolean;
            autoAdvanceToNextLesson?: boolean;
            autoAdvanceAudiobookTracks?: boolean;
            autoMoveFinishedLessons?: boolean;
            showProgressStats?: boolean;
            showDesktopLessonControls?: boolean;
            /** Format: int32 */
            currentAudiobookTrackId?: number | null;
            /** Format: double */
            currentAudiobookPosition?: number | null;
            discordReportsAvailable?: boolean;
            discordWeeklyReportEnabled?: boolean;
            hasDiscordWebhookUrl?: boolean;
            discordWeeklyReportDayOfWeek?: string | null;
            /** Format: int32 */
            discordWeeklyReportHourLocal?: number;
            /** Format: int32 */
            discordTimezoneOffsetMinutes?: number;
            hardcoverSyncEnabled?: boolean;
            hasHardcoverApiToken?: boolean;
            /** Format: date-time */
            hardcoverLastSyncAt?: string | null;
            newsImportEnabled?: boolean;
            /** Format: int32 */
            newsArticlesPerFeedPerDay?: number;
            /** Format: int32 */
            newsDeleteUnreadAfterDays?: number;
            aiProvider?: string | null;
            aiProviders?: {
                [key: string]: components["schemas"]["AiProviderConfigDto"];
            } | null;
            aiProvidersWithApiKey?: string[] | null;
            openRouterReasoningEnabled?: boolean;
            openRouterReasoningEffort?: string | null;
            openRouterStoryReasoningEnabled?: boolean;
            openRouterStoryReasoningEffort?: string | null;
            customTranslationPrompt?: string | null;
            customExplanationPrompt?: string | null;
            customStoryPrompt?: string | null;
            customSummarizationPrompt?: string | null;
            /** Format: int32 */
            srsMaxNewCards?: number;
            /** Format: int32 */
            srsMaxReviews?: number;
            srsReviewOrder?: string | null;
            srsNewCardOrder?: string | null;
            srsNewCardsIgnoreReviewLimit?: boolean;
            srsLearningStepMinutes?: string | null;
            /** Format: int32 */
            srsMaxIntervalDays?: number;
            /** Format: int32 */
            srsLapseMinimumIntervalDays?: number;
            srsCardType?: string | null;
            srsAutoCaptureExampleSentence?: boolean;
            srsExampleSentenceDisplay?: components["schemas"]["SrsExampleSentenceDisplay"];
            srsRelearningStepMinutes?: string | null;
            /** Format: double */
            srsDesiredRetention?: number;
            /** Format: int32 */
            srsDayStartHour?: number;
            srsFsrsWeights?: string | null;
            srsAutoCreateCards?: string | null;
            srsStatusSyncMode?: string | null;
            /** Format: int32 */
            srsStatusLevel3Days?: number;
            /** Format: int32 */
            srsStatusLevel4Days?: number;
            /** Format: int32 */
            srsAutoKnownDays?: number;
            srsKnownCardAction?: string | null;
            /** Format: int32 */
            srsLeechThreshold?: number;
            srsLeechAction?: string | null;
        };
        UserStatisticsDto: {
            /** Format: int32 */
            totalWords?: number;
            /** Format: int32 */
            knownWords?: number;
            /** Format: int32 */
            learningWords?: number;
            /** Format: int32 */
            totalBooks?: number;
            /** Format: int32 */
            finishedBooks?: number;
            /** Format: date-time */
            lastActivity?: string;
            /** Format: int32 */
            totalLanguages?: number;
            languageStatistics?: components["schemas"]["LanguageStatisticsDto"][] | null;
        };
        Word: {
            /** Format: int32 */
            wordId?: number;
            term: string;
            /** Format: int32 */
            status: number;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            lastEditedAt?: string | null;
            /** Format: date-time */
            lastStatusEditedAt?: string | null;
            /** Format: date-time */
            lastTranslationEditedAt?: string | null;
            /** Format: date-time */
            lastManualStatusAt?: string | null;
            /** Format: int32 */
            languageId?: number;
            /** Format: uuid */
            userId?: string;
            language?: components["schemas"]["Language"];
            user?: components["schemas"]["User"];
            translation?: components["schemas"]["WordTranslation"];
            textWords?: components["schemas"]["TextWord"][] | null;
        };
        WordDefinitionEntryDto: {
            partOfSpeech?: string | null;
            senses?: string[] | null;
        };
        WordDefinitionResponse: {
            term?: string | null;
            sourceLanguageCode?: string | null;
            entries?: components["schemas"]["WordDefinitionEntryDto"][] | null;
        };
        WordDto: {
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            /** Format: int32 */
            status?: number;
            translation?: string | null;
            isNew?: boolean;
        };
        WordEditConflictDto: {
            message?: string | null;
            word?: components["schemas"]["WordResponseDto"];
            revision?: string | null;
        };
        WordResponseDto: {
            /** Format: int32 */
            wordId?: number;
            term?: string | null;
            /** Format: int32 */
            status?: number;
            translation?: string | null;
            isNew?: boolean;
            /** Format: date-time */
            createdAt?: string;
            sentences?: components["schemas"]["TermSentenceDto"][] | null;
            sources?: components["schemas"]["TermSourceDto"][] | null;
        };
        WordResponseDtoPagedResult: {
            items: components["schemas"]["WordResponseDto"][] | null;
            /** Format: int32 */
            totalCount?: number;
            /** Format: int32 */
            pageNumber?: number;
            /** Format: int32 */
            pageSize?: number;
            /** Format: int32 */
            totalPages?: number;
        };
        WordTranslation: {
            /** Format: int32 */
            wordId?: number;
            translation: string;
            /** Format: date-time */
            createdAt?: string;
            /** Format: date-time */
            updatedAt?: string | null;
            word?: components["schemas"]["Word"];
        };
    };
    responses: never;
    parameters: never;
    requestBodies: never;
    headers: never;
    pathItems: never;
}
export type $defs = Record<string, never>;
export type operations = Record<string, never>;
