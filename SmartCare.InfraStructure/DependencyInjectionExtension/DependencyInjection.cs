using Polly;
using Microsoft.Extensions.Options;
using SmartCare.Application.Options;
using SmartCare.Domain.Mining;
using SmartCare.InfraStructure.Services.Recommendations;
using SmartCare.Application.Features.Checkout.Engines;
using SmartCare.Domain.Ordering;
using SmartCare.Application.Features.Deliveries;
using SmartCare.Domain.Dispatch;
using SmartCare.InfraStructure.Repositories;
using Hangfire;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SmartCare.Application.commens;
using SmartCare.Application.ExternalServiceInterfaces;
using SmartCare.Application.ExternalServiceInterfaces.AI;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Application.Handlers.ResponsesHandler;
using SmartCare.Application.IServices;
using SmartCare.Application.Mappings;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Helpers;
using SmartCare.Domain.Interfaces.IServices;
using SmartCare.Domain.IRepositories;
using SmartCare.Infrastructure.Data;
using SmartCare.Infrastructure.Repositories;
using SmartCare.InfraStructure.BackgroundJobImplemantations;
using SmartCare.InfraStructure.DbContexts;
using SmartCare.InfraStructure.ExternalServices;
using SmartCare.InfraStructure.ExternalServices.Payments;
using SmartCare.InfraStructure.Repositories;
using SmartCare.InfraStructure.Services;
using System.Security.Claims;
using System.Text;
using Polly.Extensions.Http;
using Microsoft.Extensions.Logging;
using Polly;
using SmartCare.Application.Handlers.RoleHandler;
using SmartCare.Application.Handlers.ClaimsHandler;

namespace SmartCare.InfraStructure.Extensions
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddInfrastructureDependencies(this IServiceCollection services, IConfiguration configuration)
        {
            // ---------- Repositories ----------
            services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
            services.AddScoped<IClientRepository, ClientRepository>();
            services.AddScoped<IAddressRepository, AddressRepository>();
            services.AddScoped<ICategoryRepository, CategoryRepository>();
            services.AddScoped<IContradictionRepository, ContradictionRepository>();
            services.AddScoped<ICompanyRepository, CompanyRepository>();
            services.AddScoped<IStoreRepository, StoreRepository>();
            services.AddScoped<IPharmacistRepository, PharmacistRepository>();
            services.AddScoped<IRateRepository, RateRepository>();
            services.AddScoped<IProductRepository, ProductRepository>();
            services.AddScoped<IFavouriteRepository, FavouriteRepository>();
            services.AddScoped<IOrderRepository, OrderRepository>();
            services.AddScoped<ICartRepository, CartRepository>();
            services.AddScoped<IReservationRepository , ReservationRepository>();
            services.AddScoped<IInventoryRepository, InventoryRepository>();
            services.AddScoped<IEmailVerificationRepository, EmailVerificationRepository>();
            services.AddScoped<IPaymentRepository, PaymentRepository>();
            services.AddPayments(configuration);
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IDeliveryRepository, DeliveryRepository>();


            services.AddScoped<ISalesRepository, SalesRepository>();
            // ---------- Handlers ---------
                services.AddScoped<IResponseHandler, ResponseHandler>();
                services.AddScoped<IClaimsProvider, PharmacistClaimsProvider>();
                services.AddScoped<IRoleLoginHandler, PharmacistRoleLoginHandler>();
            // ---------- Identity ----------
            services.AddIdentity<ApplictionUser, IdentityRole>(options =>
            {
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequireUppercase = true;
                options.Password.RequiredLength = 6;

                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Lockout.MaxFailedAccessAttempts = 5;

                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = true;
            })
            .AddEntityFrameworkStores<ApplicationDBContext>()
            .AddDefaultTokenProviders();


            // ---------- Application Services ----------
            //services.AddScoped<IAuthenticationService, AuthenticationService>();
            //services.AddScoped<IAddressService, AddressService>();
            //services.AddScoped<ICategoryService, CategoryService>();
            //services.AddScoped<ICompanyService, CompanyService>();
            //services.AddScoped<IClientService, ClientService>();
            services.AddScoped<ITokenService, TokenService>();
            //services.AddScoped<IStoreService, StoreService>();
            //services.AddScoped<IRateService, RateService>();
            //services.AddScoped<IFavouriteService, FavouriteService>();
            //services.AddScoped<ICartService, CartService > ();
            services.AddScoped<IBackgroundJobService, HangfireBackgroundJobService>();
            services.AddScoped<IResponseHandler, ResponseHandler>();
           // services.AddScoped<IProductService, ProductService>();
            services.AddScoped<IBackgroundJobService, HangfireBackgroundJobService>();
            services.AddScoped<IResponseHandler, ResponseHandler>();
            //services.AddScoped<IPaymentService, PaymentService>();
            //services.AddScoped<IOrderService, OrderService>();
            //services.AddScoped<IinventoryService, InventoryService>();
            services.AddScoped<ISqlLockManager, SqlLockManager>();
            // "People also buy": FP-Growth model built from completed orders
            services.AddOptions<MiningOptions>().Bind(configuration.GetSection("Recommendations")).ValidateOnStart();
            services.AddSingleton<IValidateOptions<MiningOptions>, MiningOptionsValidator>();
            services.AddScoped<IPurchaseBasketSource, PurchaseBasketSource>();
            services.AddSingleton<IRecommendationModelProvider, CoPurchaseModelProvider>();
            // ---------- External Services ----------
            services.AddScoped<IEmailService, EmailService>();
            services.AddScoped<IImageUploaderService, ImageUploaderService>();
            services.AddScoped<IMapService, MapService>();
            // AI Services
            var baseUrl = configuration["AiCore:BaseUrl"]?? throw new InvalidOperationException("AiCore:BaseUrl is missing from appsettings.");

            // Policies are built once: a circuit breaker created per request can never open.
            // 503 is excluded on purpose, the AI service uses it for "feature disabled".
            var transient = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .OrResult(r => r.StatusCode is System.Net.HttpStatusCode.RequestTimeout
                    or System.Net.HttpStatusCode.BadGateway or System.Net.HttpStatusCode.GatewayTimeout);
            var retry = transient.WaitAndRetryAsync(2, attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)));
            var breaker = transient.CircuitBreakerAsync(5, TimeSpan.FromSeconds(30));
            var noRetry = Policy.NoOpAsync<HttpResponseMessage>();

            services
                .AddHttpClient<IAiServices, AiCoreService>(client =>
                {
                    client.BaseAddress = new Uri(baseUrl);
                    client.Timeout = TimeSpan.FromSeconds(configuration.GetValue("AiCore:TimeoutSeconds", 30));
                    client.DefaultRequestHeaders.Add("Accept", "application/json");
                    var apiKey = configuration["AiCore:ApiKey"];
                    if (!string.IsNullOrWhiteSpace(apiKey))
                        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
                })
                // Retry only cheap, repeatable calls: not uploads (stream already read) or paid LLM chat.
                .AddPolicyHandler(request =>
                    request.Content is not MultipartFormDataContent &&
                    request.RequestUri?.AbsolutePath.EndsWith("/chat") != true
                        ? retry
                        : noRetry)
                .AddPolicyHandler(breaker);

            // ---------- Checkout ----------
            services.Configure<OrderingOptions>(configuration.GetSection("Ordering"));
            services.AddScoped<ICheckoutStore, CheckoutStore>();
            services.AddScoped<IBasketEngine, BasketEngine>();
            services.AddScoped<IQuoteEngine, QuoteEngine>();
            services.AddScoped<IReservationEngine, ReservationEngine>();
            services.AddScoped<IPostOrderEngine, PostOrderEngine>();
            services.AddScoped<IOrderExpirationJob, OrderExpirationJob>();
            services.AddScoped<IStockStatusJob, StockStatusJob>();

            // ---------- Delivery ----------
            if ((configuration["Delivery:CodeSecret"]?.Length ?? 0) < 32)
                throw new InvalidOperationException("Delivery:CodeSecret (32+ characters) is missing from configuration.");
            services.Configure<DeliveryOptions>(configuration.GetSection("Delivery"));
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<IDeliveryStore, DeliveryStore>();
            services.AddScoped<IDispatchService, DispatchService>();

            // ---------- Configurations ----------
            services.Configure<CloudinarySettings>(configuration.GetSection("cloudinary"));
            services.Configure<EmailSettings>(configuration.GetSection("EmailSettings"));

            var jwtSettings = new JwtSettings();
            configuration.GetSection("JwtSettings").Bind(jwtSettings);
            services.AddSingleton(jwtSettings);

            // ---------- Hangfire ----------
            services.AddHangfire(x => x.UseSqlServerStorage(configuration.GetConnectionString("Cloud")));
            services.AddHangfireServer();

            // ---------- AutoMapper ----------
            services.AddAutoMapper(typeof(CartMappingProfile));

            // ---------- JWT Authentication ----------
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.RequireHttpsMetadata = false;
                options.SaveToken = true;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = jwtSettings.ValidateIssuer,
                    ValidIssuer = jwtSettings.Issuer,
                    ValidateAudience = jwtSettings.ValidateAudience,
                    ValidAudience = jwtSettings.Audience,
                    ValidateIssuerSigningKey = jwtSettings.ValidateIssuerSigningKey,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Key)),
                    ValidateLifetime = jwtSettings.ValidateLifeTime,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };

                // -------- Custom JWT validation + SignalR support --------
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                        var securityStamp = context.Principal?.FindFirst("security_stamp")?.Value;

                        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(securityStamp))
                        {
                            context.Fail("Invalid token claims.");
                            return;
                        }

                        var dbContext = context.HttpContext.RequestServices.GetRequiredService<ApplicationDBContext>();
                        var user = await dbContext.Users
                            .AsNoTracking()
                            .FirstOrDefaultAsync(u => u.Id == userId);

                        if (user == null)
                        {
                            context.Fail("User not found.");
                            return;
                        }

                        if (!string.Equals(user.SecurityStamp, securityStamp, StringComparison.Ordinal))
                        {
                            context.Fail("Security stamp mismatch - token revoked.");
                        }
                    },

                    OnMessageReceived = context =>
                    {
                        // Allow JWT in SignalR WebSocket requests
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;

                        // ✅ No NameIdentifierUserIdProvider needed
                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/payment"))
                        {
                            context.Token = accessToken;
                        }

                        return Task.CompletedTask;
                    }
                };
            });

            return services;
        }
    }
}
