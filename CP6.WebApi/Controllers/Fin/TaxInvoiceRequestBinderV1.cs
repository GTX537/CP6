using System.ComponentModel.DataAnnotations;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CP6.Core.Services.Fin;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Binders;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.Options;

namespace CP6.WebApi.Controllers.Fin;

public sealed class TaxInvoiceRequestBinderV1(IOptions<MvcOptions> mvc, IOptions<JsonOptions> json,
    IModelMetadataProvider metadata, IHttpRequestStreamReaderFactory readers, IObjectModelValidator validator,
    ILoggerFactory logs) : IModelBinder
{
    public async Task BindModelAsync(ModelBindingContext context)
    {
        // 旧合同沿用 MVC 的正文读取、字段错误和验证。回读同一正文保留原始 JSON 的字节位置。
        var request = context.HttpContext.Request;
        request.EnableBuffering();
        var extension = nameof(TaxInvoiceCommandV1.BusinessEffectKey);
        var wireName = json.Value.JsonSerializerOptions.PropertyNamingPolicy?.ConvertName(extension) ?? extension;
        var legacyFormats = mvc.Value.InputFormatters.Select(formatter => formatter is SystemTextJsonInputFormatter stock
            ? new LegacyJsonFormatter(stock, wireName, json.Value.AllowInputFormatterExceptionMessages) : formatter).ToArray();
        var legacy = await Read(context, legacyFormats);

        BoundTaxInvoiceV1? adopted = null;
        if (legacy.ModelState.Keys.Any(key => key.Equals("$." + wireName, StringComparison.OrdinalIgnoreCase)) &&
            Guid.TryParse(request.Headers["X-Finance-Context"].FirstOrDefault(), out var financeContext) && financeContext != Guid.Empty)
        {
            request.Body.Position = 0;
            var features = context.HttpContext.Features;
            var original = features.Get<IRequestBodyPipeFeature>();
            var reader = PipeReader.Create(request.Body, new StreamPipeReaderOptions(leaveOpen: true));
            features.Set<IRequestBodyPipeFeature>(new ReplayBody(reader));
            try { adopted = await Read(context, mvc.Value.InputFormatters); }
            finally
            {
                features.Set(original);
                await reader.CompleteAsync();
            }
        }
        else if (!legacy.ModelState.IsValid)
        {
            context.ModelState.Merge(legacy.ModelState);
            context.Result = ModelBindingResult.Success(null);
            return;
        }

        context.HttpContext.Features.Set(new TaxInvoiceHttpInputV1(legacy, adopted));
        var bound = adopted ?? legacy;
        context.Result = ModelBindingResult.Success(bound.ModelState.IsValid ? bound.Command : null);
    }

    private async Task<BoundTaxInvoiceV1> Read(ModelBindingContext parent, IList<IInputFormatter> formatters)
    {
        var state = new ModelStateDictionary(mvc.Value.MaxModelValidationErrors);
        var action = new ActionContext(parent.HttpContext, parent.ActionContext.RouteData, parent.ActionContext.ActionDescriptor, state);
        var body = DefaultModelBindingContext.CreateBindingContext(action, parent.ValueProvider,
            metadata.GetMetadataForType(typeof(TaxInvoiceCommandV1)), new BindingInfo { BindingSource = BindingSource.Body }, parent.FieldName);
        await new BodyModelBinder(formatters, readers, logs, mvc.Value).BindModelAsync(body);
        var command = body.Result.Model as TaxInvoiceCommandV1;
        if (command is null)
            state.TryAddModelError(parent.FieldName, new RequiredAttribute().FormatErrorMessage(parent.FieldName));
        else
            validator.Validate(action, body.ValidationState, parent.ModelName, command);
        return new(command, state);
    }

    private sealed record ReplayBody(PipeReader Reader) : IRequestBodyPipeFeature;

    private sealed class LegacyJsonFormatter : TextInputFormatter, IInputFormatterExceptionPolicy
    {
        private readonly JsonSerializerOptions serializer;
        private readonly bool exposeErrors;

        internal LegacyJsonFormatter(SystemTextJsonInputFormatter stock, string wireName, bool exposeErrors)
        {
            foreach (var encoding in stock.SupportedEncodings) SupportedEncodings.Add(encoding);
            foreach (var mediaType in stock.SupportedMediaTypes) SupportedMediaTypes.Add(mediaType);
            this.exposeErrors = exposeErrors;
            serializer = new JsonSerializerOptions(stock.SerializerOptions);
            serializer.TypeInfoResolver = serializer.TypeInfoResolver!.WithAddedModifier(info =>
            {
                if (info.Type == typeof(TaxInvoiceCommandV1))
                    info.Properties.Remove(info.Properties.Single(property => property.Name == wireName));
            });
        }

        public InputFormatterExceptionPolicy ExceptionPolicy => InputFormatterExceptionPolicy.MalformedInputExceptions;

        public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context, Encoding encoding)
        {
            var request = context.HttpContext.Request;
            try
            {
                var command = await Deserialize(request, encoding, context.ModelType);
                return command is null && !context.TreatEmptyInputAsDefaultValue
                    ? InputFormatterResult.NoValue() : InputFormatterResult.Success(command);
            }
            catch (JsonException error)
            {
                var reported = exposeErrors ? new InputFormatterException(error.Message, error) : (Exception)error;
                context.ModelState.TryAddModelError(error.Path ?? string.Empty, reported, context.Metadata);
                return InputFormatterResult.Failure();
            }
            catch (Exception error) when (error is FormatException or OverflowException)
            {
                context.ModelState.TryAddModelError(string.Empty, error, context.Metadata);
                return InputFormatterResult.Failure();
            }
        }

        private async ValueTask<object?> Deserialize(HttpRequest request, Encoding encoding, Type type)
        {
            if (encoding.CodePage != Encoding.UTF8.CodePage)
            {
                await using var transcoded = Encoding.CreateTranscodingStream(request.Body, encoding, Encoding.UTF8, leaveOpen: true);
                return await JsonSerializer.DeserializeAsync(transcoded, type, serializer, request.HttpContext.RequestAborted);
            }

            if (AppContext.TryGetSwitch("Microsoft.AspNetCore.UseStreamBasedJsonParsing", out var useStream) && useStream)
                return await JsonSerializer.DeserializeAsync(request.Body, type, serializer, request.HttpContext.RequestAborted);
            return await JsonSerializer.DeserializeAsync(request.BodyReader, type, serializer, request.HttpContext.RequestAborted);
        }
    }
}

internal sealed record BoundTaxInvoiceV1(TaxInvoiceCommandV1? Command, ModelStateDictionary ModelState);

internal sealed class TaxInvoiceHttpInputV1
{
    private readonly BoundTaxInvoiceV1 legacy;
    private readonly BoundTaxInvoiceV1? adopted;
    private bool bound;

    internal TaxInvoiceHttpInputV1(BoundTaxInvoiceV1 legacy, BoundTaxInvoiceV1? adopted)
    {
        this.legacy = legacy;
        this.adopted = adopted;
    }

    internal ModelStateDictionary? UnboundLegacyFailure => !bound && !legacy.ModelState.IsValid ? legacy.ModelState : null;

    internal TaxInvoiceCommandV1 Bind(bool registered)
    {
        bound = true;
        var selected = registered ? adopted ?? legacy : legacy;
        if (!selected.ModelState.IsValid) throw new TaxInvoiceInputRejectedV1(selected.ModelState);
        return selected.Command!;
    }
}

internal sealed class TaxInvoiceInputRejectedV1(ModelStateDictionary modelState) : Exception
{
    internal ModelStateDictionary ModelState { get; } = modelState;
}
