// BrutalForge Jolt shim. Implements the C entry points of Brutal.Jolt's LibraryImports that the engine reaches,
// with the same names, argument types and ownership rules, so the managed bindings run unchanged on platforms
// Ahwoo.BRUTAL.Jolt.Native does not ship. tools/Build-Natives.ps1 builds it; README.md lists how the export set
// is derived and checked.
//
// ABI rules (from the generated bindings):
// - A handle is the native object pointer. Derived handles convert to base handles by pointer identity, which
//   holds for the single-inheritance chains used here (static_cast keeps that explicit).
// - float3 is 12 bytes and floatQuat 16 bytes by value; structs passed by pointer use Jolt's own layout, which
//   the static_asserts below pin to the managed declarations.
// - Create returns an owned handle: RefTarget objects carry one reference (Release drops it), others are deleted
//   by Destroy. Getters of by-value members return an owned copy; getters of references return borrowed handles.

#include <Jolt/Jolt.h>

#include <Jolt/Core/Factory.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Core/LinearCurve.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Body/BodyInterface.h>
#include <Jolt/Physics/Body/BodyLockInterface.h>
#include <Jolt/Physics/Character/CharacterVirtual.h>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseLayerInterfaceTable.h>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseQuery.h>
#include <Jolt/Physics/Collision/BroadPhase/ObjectVsBroadPhaseLayerFilterTable.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/CollisionCollector.h>
#include <Jolt/Physics/Collision/GroupFilterTable.h>
#include <Jolt/Physics/Collision/NarrowPhaseQuery.h>
#include <Jolt/Physics/Collision/ObjectLayerPairFilterTable.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/ShapeCast.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>
#include <Jolt/Physics/Collision/Shape/TriangleShape.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/Physics/Vehicle/VehicleCollisionTester.h>
#include <Jolt/Physics/Vehicle/VehicleConstraint.h>
#include <Jolt/Physics/Vehicle/WheeledVehicleController.h>
#include <Jolt/RegisterTypes.h>

#include <atomic>
#include <cstddef>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

using namespace JPH;

#if defined(_WIN32)
#define SHIM_EXPORT extern "C" __declspec(dllexport)
#else
#define SHIM_EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace
{
    struct F3 { float x, y, z; };
    struct FQ { float x, y, z, w; };
    using Bool8 = uint8;

    Vec3 V(F3 v) { return Vec3(v.x, v.y, v.z); }
    RVec3 R(F3 v) { return RVec3(v.x, v.y, v.z); }
    Quat Q(FQ q) { return Quat(q.x, q.y, q.z, q.w); }
    F3 F(Vec3Arg v) { return { v.GetX(), v.GetY(), v.GetZ() }; }
    FQ F(QuatArg q) { return { q.GetX(), q.GetY(), q.GetZ(), q.GetW() }; }
    BodyID Id(uint32 id) { return BodyID(id); }
    uint32 Id(const BodyID& id) { return id.GetIndexAndSequenceNumber(); }

    thread_local std::string lastError;
    void SetLastError(const String& message) { lastError.assign(message.c_str(), message.size()); }

    template <class T> T* Owned(T* object) { object->AddRef(); return object; }

    // Null filter handles mean "accept everything", as Jolt's default arguments do.
    const BroadPhaseLayerFilter defaultBroadPhaseFilter;
    const ObjectLayerFilter defaultObjectLayerFilter;
    const BodyFilter defaultBodyFilter;
    const ShapeFilter defaultShapeFilter;
    const BroadPhaseLayerFilter& Or(const BroadPhaseLayerFilter* f) { return f != nullptr ? *f : defaultBroadPhaseFilter; }
    const ObjectLayerFilter& Or(const ObjectLayerFilter* f) { return f != nullptr ? *f : defaultObjectLayerFilter; }
    const BodyFilter& Or(const BodyFilter* f) { return f != nullptr ? *f : defaultBodyFilter; }
    const ShapeFilter& Or(const ShapeFilter* f) { return f != nullptr ? *f : defaultShapeFilter; }
}

// Managed struct layouts (Brutal.Jolt Generated/Structs) that cross the boundary by pointer.
static_assert(sizeof(RRayCast) == 32 && offsetof(RRayCast, mDirection) == 16, "RRayCast layout");
static_assert(sizeof(RShapeCast) == 144 && offsetof(RShapeCast, mScale) == 16 && offsetof(RShapeCast, mCenterOfMassStart) == 32
    && offsetof(RShapeCast, mDirection) == 96 && offsetof(RShapeCast, mShapeWorldBounds) == 112, "RShapeCast layout");
static_assert(sizeof(ShapeCastResult) == 1136 && offsetof(ShapeCastResult, mShape1Face) == 64 && offsetof(ShapeCastResult, mShape2Face) == 592
    && offsetof(ShapeCastResult, mFraction) == 1120 && offsetof(ShapeCastResult, mIsBackFaceHit) == 1124, "ShapeCastResult layout");
static_assert(sizeof(CharacterContact) == 128 && offsetof(CharacterContact, mPosition) == 16 && offsetof(CharacterContact, mDistance) == 80
    && offsetof(CharacterContact, mMotionTypeB) == 88 && offsetof(CharacterContact, mCharacterB) == 96 && offsetof(CharacterContact, mUserData) == 104
    && offsetof(CharacterContact, mMaterial) == 112 && offsetof(CharacterContact, mHadCollision) == 120
    && offsetof(CharacterContact, mIsBackFacingContact) == 123, "CharacterContact layout");
static_assert(sizeof(CharacterContactSettings) == 2, "CharacterContactSettings layout");
static_assert(sizeof(CharacterVirtual::ExtendedUpdateSettings) == 64 && offsetof(CharacterVirtual::ExtendedUpdateSettings, mWalkStairsStepUp) == 16
    && offsetof(CharacterVirtual::ExtendedUpdateSettings, mWalkStairsMinStepForward) == 32, "ExtendedUpdateSettings layout");
static_assert(sizeof(F3) == 12 && sizeof(FQ) == 16, "vector layout");

// ---- Process setup --------------------------------------------------------------------------------------------

SHIM_EXPORT void Jolt_RegisterDefaultAllocator() { RegisterDefaultAllocator(); }
SHIM_EXPORT void Jolt_RegisterTypes() { RegisterTypes(); }
SHIM_EXPORT void Jolt_UnregisterTypes() { UnregisterTypes(); }
SHIM_EXPORT const char* Jolt_GetLastError() { return lastError.c_str(); }
SHIM_EXPORT Factory* Factory_Create() { return new Factory(); }
SHIM_EXPORT void Factory_Destroy(Factory* self) { delete self; }
SHIM_EXPORT Factory* Factory_GetInstance() { return Factory::sInstance; }
SHIM_EXPORT void Factory_SetInstance(Factory* value) { Factory::sInstance = value; }
SHIM_EXPORT TempAllocatorImpl* TempAllocatorImpl_Create(size_t size) { return new TempAllocatorImpl(size); }
SHIM_EXPORT void TempAllocatorImpl_Destroy(TempAllocatorImpl* self) { delete self; }
SHIM_EXPORT JobSystemThreadPool* JobSystemThreadPool_Create(uint32 maxJobs, uint32 maxBarriers, int numThreads) { return new JobSystemThreadPool(maxJobs, maxBarriers, numThreads); }
SHIM_EXPORT void JobSystemThreadPool_Destroy(JobSystemThreadPool* self) { delete self; }

// ---- Layers and filters ---------------------------------------------------------------------------------------

SHIM_EXPORT BroadPhaseLayerInterfaceTable* BroadPhaseLayerInterfaceTable_Create(uint32 numObjectLayers, uint32 numBroadPhaseLayers) { return new BroadPhaseLayerInterfaceTable(numObjectLayers, numBroadPhaseLayers); }
SHIM_EXPORT void BroadPhaseLayerInterfaceTable_Destroy(BroadPhaseLayerInterfaceTable* self) { delete self; }
SHIM_EXPORT void BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(BroadPhaseLayerInterfaceTable* self, uint16 objectLayer, uint8 broadPhaseLayer) { self->MapObjectToBroadPhaseLayer(objectLayer, BroadPhaseLayer(broadPhaseLayer)); }
SHIM_EXPORT ObjectLayerPairFilterTable* ObjectLayerPairFilterTable_Create(uint32 numObjectLayers) { return new ObjectLayerPairFilterTable(numObjectLayers); }
SHIM_EXPORT void ObjectLayerPairFilterTable_Destroy(ObjectLayerPairFilterTable* self) { delete self; }
SHIM_EXPORT void ObjectLayerPairFilterTable_EnableCollision(ObjectLayerPairFilterTable* self, uint16 layer1, uint16 layer2) { self->EnableCollision(layer1, layer2); }
SHIM_EXPORT ObjectVsBroadPhaseLayerFilterTable* ObjectVsBroadPhaseLayerFilterTable_Create(BroadPhaseLayerInterface* broadPhaseLayerInterface, uint32 numBroadPhaseLayers, ObjectLayerPairFilter* objectLayerPairFilter, uint32 numObjectLayers)
{
    return new ObjectVsBroadPhaseLayerFilterTable(*broadPhaseLayerInterface, numBroadPhaseLayers, *objectLayerPairFilter, numObjectLayers);
}
SHIM_EXPORT void ObjectVsBroadPhaseLayerFilterTable_Destroy(ObjectVsBroadPhaseLayerFilterTable* self) { delete self; }
SHIM_EXPORT DefaultBroadPhaseLayerFilter* DefaultBroadPhaseLayerFilter_Create(ObjectVsBroadPhaseLayerFilter* filter, uint16 layer) { return new DefaultBroadPhaseLayerFilter(*filter, layer); }
SHIM_EXPORT void DefaultBroadPhaseLayerFilter_Destroy(DefaultBroadPhaseLayerFilter* self) { delete self; }
SHIM_EXPORT DefaultObjectLayerFilter* DefaultObjectLayerFilter_Create(ObjectLayerPairFilter* filter, uint16 layer) { return new DefaultObjectLayerFilter(*filter, layer); }
SHIM_EXPORT void DefaultObjectLayerFilter_Destroy(DefaultObjectLayerFilter* self) { delete self; }
SHIM_EXPORT BodyFilter* BodyFilter_Create() { return new BodyFilter(); }
SHIM_EXPORT void BodyFilter_Destroy(BodyFilter* self) { delete self; }
SHIM_EXPORT ShapeFilter* ShapeFilter_Create() { return new ShapeFilter(); }
SHIM_EXPORT void ShapeFilter_Destroy(ShapeFilter* self) { delete self; }
SHIM_EXPORT GroupFilterTable* GroupFilterTable_Create(uint32 numSubGroups) { return Owned(new GroupFilterTable(numSubGroups)); }
SHIM_EXPORT void GroupFilterTable_DisableCollision(GroupFilterTable* self, uint32 subGroup1, uint32 subGroup2) { self->DisableCollision(subGroup1, subGroup2); }
SHIM_EXPORT void GroupFilter_Release(GroupFilter* self) { self->Release(); }
SHIM_EXPORT CollisionGroup* CollisionGroup_Create_2(GroupFilter* filter, uint32 groupID, uint32 subGroupID) { return new CollisionGroup(filter, groupID, subGroupID); }
SHIM_EXPORT void CollisionGroup_Destroy(CollisionGroup* self) { delete self; }

// A BodyFilter whose callbacks are managed thunks (ManagedBodyFilter); unset callbacks keep Jolt's behaviour.
namespace
{
    struct BodyFilterProxy final : BodyFilter
    {
        intptr_t userData = 0;
        Bool8 (*shouldCollide)(uint32, intptr_t) = nullptr;
        Bool8 (*shouldCollideLocked)(Body*, intptr_t) = nullptr;
        bool ShouldCollide(const BodyID& id) const override { return shouldCollide != nullptr ? shouldCollide(Id(id), userData) != 0 : BodyFilter::ShouldCollide(id); }
        bool ShouldCollideLocked(const Body& body) const override { return shouldCollideLocked != nullptr ? shouldCollideLocked(const_cast<Body*>(&body), userData) != 0 : BodyFilter::ShouldCollideLocked(body); }
    };
}
SHIM_EXPORT BodyFilterProxy* BodyFilter_CreateProxy(intptr_t userData) { auto* proxy = new BodyFilterProxy(); proxy->userData = userData; return proxy; }
SHIM_EXPORT void BodyFilter_DestroyProxy(BodyFilterProxy* self) { delete self; }
SHIM_EXPORT BodyFilter* BodyFilter_ProxyGetBase(BodyFilterProxy* self) { return self; }
SHIM_EXPORT void BodyFilter_ProxySetShouldCollide(BodyFilterProxy* self, Bool8 (*callback)(uint32, intptr_t)) { self->shouldCollide = callback; }
SHIM_EXPORT void BodyFilter_ProxySetShouldCollideLocked(BodyFilterProxy* self, Bool8 (*callback)(Body*, intptr_t)) { self->shouldCollideLocked = callback; }

// ---- Shapes ---------------------------------------------------------------------------------------------------

SHIM_EXPORT Shape* ShapeSettings_CreateShape(ShapeSettings* self)
{
    ShapeSettings::ShapeResult result = self->Create();
    if (result.HasError())
    {
        SetLastError(result.GetError());
        return nullptr;
    }
    return Owned(result.Get().GetPtr());
}
SHIM_EXPORT void ShapeSettings_Release(ShapeSettings* self) { self->Release(); }
SHIM_EXPORT void Shape_Release(Shape* self) { self->Release(); }
SHIM_EXPORT BoxShapeSettings* BoxShapeSettings_Create_2(F3 halfExtent, float convexRadius, PhysicsMaterial* material) { return Owned(new BoxShapeSettings(V(halfExtent), convexRadius, material)); }
SHIM_EXPORT SphereShapeSettings* SphereShapeSettings_Create_2(float radius, PhysicsMaterial* material) { return Owned(new SphereShapeSettings(radius, material)); }
SHIM_EXPORT CapsuleShapeSettings* CapsuleShapeSettings_Create_2(float halfHeightOfCylinder, float radius, PhysicsMaterial* material) { return Owned(new CapsuleShapeSettings(halfHeightOfCylinder, radius, material)); }
SHIM_EXPORT TriangleShapeSettings* TriangleShapeSettings_Create_2(F3 v1, F3 v2, F3 v3, float convexRadius, PhysicsMaterial* material) { return Owned(new TriangleShapeSettings(V(v1), V(v2), V(v3), convexRadius, material)); }
SHIM_EXPORT ConvexHullShapeSettings* ConvexHullShapeSettings_Create(const F3* points, size_t pointsCount, float convexRadius, PhysicsMaterial* material)
{
    Array<Vec3> hull;
    hull.reserve(pointsCount);
    for (size_t i = 0; i < pointsCount; ++i)
        hull.push_back(V(points[i]));
    return Owned(new ConvexHullShapeSettings(hull, convexRadius, material));
}
SHIM_EXPORT StaticCompoundShapeSettings* StaticCompoundShapeSettings_Create() { return Owned(new StaticCompoundShapeSettings()); }
SHIM_EXPORT void CompoundShapeSettings_AddShape(CompoundShapeSettings* self, F3 position, FQ rotation, ShapeSettings* shape, uint32 userData) { self->AddShape(V(position), Q(rotation), shape, userData); }

// ---- Bodies ---------------------------------------------------------------------------------------------------

SHIM_EXPORT Body* Body_GetFixedToWorld() { return &Body::sFixedToWorld; }
SHIM_EXPORT Bool8 Body_IsSensor(Body* self) { return self->IsSensor(); }
SHIM_EXPORT BodyCreationSettings* BodyCreationSettings_Create_3(Shape* shape, F3 position, FQ rotation, uint8 motionType, uint16 objectLayer)
{
    return new BodyCreationSettings(shape, R(position), Q(rotation), EMotionType(motionType), objectLayer);
}
SHIM_EXPORT void BodyCreationSettings_Destroy(BodyCreationSettings* self) { delete self; }
SHIM_EXPORT MassProperties* BodyCreationSettings_GetMassPropertiesOverride(BodyCreationSettings* self) { return new MassProperties(self->mMassPropertiesOverride); }
SHIM_EXPORT void BodyCreationSettings_SetMassPropertiesOverride(BodyCreationSettings* self, MassProperties* value) { self->mMassPropertiesOverride = *value; }
SHIM_EXPORT void BodyCreationSettings_SetOverrideMassProperties(BodyCreationSettings* self, uint8 value) { self->mOverrideMassProperties = EOverrideMassProperties(value); }
SHIM_EXPORT void BodyCreationSettings_SetAngularDamping(BodyCreationSettings* self, float value) { self->mAngularDamping = value; }
SHIM_EXPORT void BodyCreationSettings_SetLinearDamping(BodyCreationSettings* self, float value) { self->mLinearDamping = value; }
SHIM_EXPORT void BodyCreationSettings_SetFriction(BodyCreationSettings* self, float value) { self->mFriction = value; }
SHIM_EXPORT void BodyCreationSettings_SetGravityFactor(BodyCreationSettings* self, float value) { self->mGravityFactor = value; }
SHIM_EXPORT void BodyCreationSettings_SetIsSensor(BodyCreationSettings* self, Bool8 value) { self->mIsSensor = value != 0; }
SHIM_EXPORT void BodyCreationSettings_SetCollideKinematicVsNonDynamic(BodyCreationSettings* self, Bool8 value) { self->mCollideKinematicVsNonDynamic = value != 0; }
SHIM_EXPORT void MassProperties_SetMass(MassProperties* self, float value) { self->mMass = value; }
SHIM_EXPORT void MassProperties_Destroy(MassProperties* self) { delete self; }

SHIM_EXPORT uint32 BodyInterface_CreateAndAddBody(BodyInterface* self, BodyCreationSettings* settings, int activation) { return Id(self->CreateAndAddBody(*settings, EActivation(activation))); }
SHIM_EXPORT void BodyInterface_AddBody(BodyInterface* self, uint32 id, int activation) { self->AddBody(Id(id), EActivation(activation)); }
SHIM_EXPORT void BodyInterface_RemoveBody(BodyInterface* self, uint32 id) { self->RemoveBody(Id(id)); }
SHIM_EXPORT void BodyInterface_DestroyBody(BodyInterface* self, uint32 id) { self->DestroyBody(Id(id)); }
SHIM_EXPORT Bool8 BodyInterface_IsAdded(BodyInterface* self, uint32 id) { return self->IsAdded(Id(id)); }
SHIM_EXPORT void BodyInterface_ActivateBody(BodyInterface* self, uint32 id) { self->ActivateBody(Id(id)); }
SHIM_EXPORT void BodyInterface_AddImpulse(BodyInterface* self, uint32 id, F3 impulse) { self->AddImpulse(Id(id), V(impulse)); }
SHIM_EXPORT void BodyInterface_AddImpulse_2(BodyInterface* self, uint32 id, F3 impulse, F3 point) { self->AddImpulse(Id(id), V(impulse), R(point)); }
SHIM_EXPORT F3 BodyInterface_GetLinearVelocity(BodyInterface* self, uint32 id) { return F(self->GetLinearVelocity(Id(id))); }
SHIM_EXPORT void BodyInterface_SetLinearVelocity(BodyInterface* self, uint32 id, F3 velocity) { self->SetLinearVelocity(Id(id), V(velocity)); }
SHIM_EXPORT uint8 BodyInterface_GetMotionType(BodyInterface* self, uint32 id) { return uint8(self->GetMotionType(Id(id))); }
SHIM_EXPORT uint16 BodyInterface_GetObjectLayer(BodyInterface* self, uint32 id) { return self->GetObjectLayer(Id(id)); }
SHIM_EXPORT F3 BodyInterface_GetPosition(BodyInterface* self, uint32 id) { return F(Vec3(self->GetPosition(Id(id)))); }
SHIM_EXPORT FQ BodyInterface_GetRotation(BodyInterface* self, uint32 id) { return F(self->GetRotation(Id(id))); }
SHIM_EXPORT Bool8 BodyInterface_IsSensor(BodyInterface* self, uint32 id) { return self->IsSensor(Id(id)); }
SHIM_EXPORT void BodyInterface_MoveKinematic(BodyInterface* self, uint32 id, F3 position, FQ rotation, float deltaTime) { self->MoveKinematic(Id(id), R(position), Q(rotation), deltaTime); }
SHIM_EXPORT void BodyInterface_SetPositionAndRotation(BodyInterface* self, uint32 id, F3 position, FQ rotation, int activation) { self->SetPositionAndRotation(Id(id), R(position), Q(rotation), EActivation(activation)); }
SHIM_EXPORT void BodyInterface_SetCollisionGroup(BodyInterface* self, uint32 id, CollisionGroup* group) { self->SetCollisionGroup(Id(id), *group); }
SHIM_EXPORT void BodyInterface_SetShape(BodyInterface* self, uint32 id, Shape* shape, Bool8 updateMassProperties, int activation) { self->SetShape(Id(id), shape, updateMassProperties != 0, EActivation(activation)); }
SHIM_EXPORT Body* BodyLockInterface_TryGetBody(BodyLockInterface* self, uint32 id) { return self->TryGetBody(Id(id)); }

// ---- Physics system -------------------------------------------------------------------------------------------

SHIM_EXPORT PhysicsSystem* PhysicsSystem_Create() { return new PhysicsSystem(); }
SHIM_EXPORT void PhysicsSystem_Destroy(PhysicsSystem* self) { delete self; }
SHIM_EXPORT void PhysicsSystem_Init(PhysicsSystem* self, uint32 maxBodies, uint32 numBodyMutexes, uint32 maxBodyPairs, uint32 maxContactConstraints,
    BroadPhaseLayerInterface* broadPhaseLayerInterface, ObjectVsBroadPhaseLayerFilter* objectVsBroadPhaseLayerFilter, ObjectLayerPairFilter* objectLayerPairFilter)
{
    self->Init(maxBodies, numBodyMutexes, maxBodyPairs, maxContactConstraints, *broadPhaseLayerInterface, *objectVsBroadPhaseLayerFilter, *objectLayerPairFilter);
}
SHIM_EXPORT uint32 PhysicsSystem_Update(PhysicsSystem* self, float deltaTime, int collisionSteps, TempAllocator* allocator, JobSystem* jobs) { return uint32(self->Update(deltaTime, collisionSteps, allocator, jobs)); }
SHIM_EXPORT BodyInterface* PhysicsSystem_GetBodyInterface(PhysicsSystem* self) { return &self->GetBodyInterface(); }
SHIM_EXPORT BodyLockInterfaceNoLock* PhysicsSystem_GetBodyLockInterfaceNoLock(PhysicsSystem* self) { return const_cast<BodyLockInterfaceNoLock*>(&self->GetBodyLockInterfaceNoLock()); }
SHIM_EXPORT BroadPhaseQuery* PhysicsSystem_GetBroadPhaseQuery(PhysicsSystem* self) { return const_cast<BroadPhaseQuery*>(&self->GetBroadPhaseQuery()); }
SHIM_EXPORT NarrowPhaseQuery* PhysicsSystem_GetNarrowPhaseQuery(PhysicsSystem* self) { return const_cast<NarrowPhaseQuery*>(&self->GetNarrowPhaseQuery()); }
SHIM_EXPORT F3 PhysicsSystem_GetGravity(PhysicsSystem* self) { return F(self->GetGravity()); }
SHIM_EXPORT void PhysicsSystem_SetGravity(PhysicsSystem* self, F3 gravity) { self->SetGravity(V(gravity)); }
SHIM_EXPORT void PhysicsSystem_AddConstraint(PhysicsSystem* self, Constraint* constraint) { self->AddConstraint(constraint); }
SHIM_EXPORT void PhysicsSystem_RemoveConstraint(PhysicsSystem* self, Constraint* constraint) { self->RemoveConstraint(constraint); }
SHIM_EXPORT void PhysicsSystem_AddStepListener(PhysicsSystem* self, PhysicsStepListener* listener) { self->AddStepListener(listener); }
SHIM_EXPORT void PhysicsSystem_RemoveStepListener(PhysicsSystem* self, PhysicsStepListener* listener) { self->RemoveStepListener(listener); }
SHIM_EXPORT void PhysicsSystem_SetContactListener(PhysicsSystem* self, ContactListener* listener) { self->SetContactListener(listener); }

// ---- Queries --------------------------------------------------------------------------------------------------
// Each writes up to capacity hits and returns how many the query found in total.

namespace
{
    struct BodyIdCollector final : CollideShapeBodyCollector
    {
        uint32* buffer; uint32 capacity; uint32 total = 0;
        BodyIdCollector(uint32* inBuffer, uint32 inCapacity) : buffer(inBuffer), capacity(inCapacity) { }
        void AddHit(const BodyID& id) override { if (total < capacity) buffer[total] = Id(id); ++total; }
    };
    struct ManagedRayCastResult { uint32 bodyID; float fraction; uint32 subShapeID2; };
    struct RayCollector final : CastRayCollector
    {
        ManagedRayCastResult* buffer; uint32 capacity; uint32 total = 0;
        RayCollector(ManagedRayCastResult* inBuffer, uint32 inCapacity) : buffer(inBuffer), capacity(inCapacity) { }
        void AddHit(const RayCastResult& hit) override
        {
            if (total < capacity)
                buffer[total] = { Id(hit.mBodyID), hit.mFraction, hit.mSubShapeID2.GetValue() };
            ++total;
        }
    };
    struct ShapeCollector final : CastShapeCollector
    {
        ShapeCastResult* buffer; uint32 capacity; uint32 total = 0;
        ShapeCollector(ShapeCastResult* inBuffer, uint32 inCapacity) : buffer(inBuffer), capacity(inCapacity) { }
        void AddHit(const ShapeCastResult& hit) override { if (total < capacity) std::memcpy(static_cast<void*>(&buffer[total]), &hit, sizeof(ShapeCastResult)); ++total; }
    };
}
SHIM_EXPORT uint32 BroadPhaseQuery_CollideSphere(BroadPhaseQuery* self, F3 center, float radius, uint32* buffer, uint32 capacity, BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter)
{
    BodyIdCollector collector(buffer, capacity);
    self->CollideSphere(V(center), radius, collector, Or(broadPhaseLayerFilter), Or(objectLayerFilter));
    return collector.total;
}
SHIM_EXPORT uint32 NarrowPhaseQuery_CastRay_2(NarrowPhaseQuery* self, const RRayCast* ray, RayCastSettings* settings, ManagedRayCastResult* buffer, uint32 capacity,
    BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter, BodyFilter* bodyFilter, ShapeFilter* shapeFilter)
{
    RayCollector collector(buffer, capacity);
    const RayCastSettings defaults;
    self->CastRay(*ray, settings != nullptr ? *settings : defaults, collector, Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter));
    return collector.total;
}
SHIM_EXPORT uint32 NarrowPhaseQuery_CastShape(NarrowPhaseQuery* self, const RShapeCast* shapeCast, ShapeCastSettings* settings, F3 baseOffset, ShapeCastResult* buffer, uint32 capacity,
    BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter, BodyFilter* bodyFilter, ShapeFilter* shapeFilter)
{
    ShapeCollector collector(buffer, capacity);
    const ShapeCastSettings defaults;
    self->CastShape(*shapeCast, settings != nullptr ? *settings : defaults, R(baseOffset), collector, Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter));
    return collector.total;
}
SHIM_EXPORT RayCastSettings* RayCastSettings_Create() { return new RayCastSettings(); }
SHIM_EXPORT void RayCastSettings_Destroy(RayCastSettings* self) { delete self; }
SHIM_EXPORT void RayCastSettings_SetBackFaceModeTriangles(RayCastSettings* self, uint8 value) { self->mBackFaceModeTriangles = EBackFaceMode(value); }
SHIM_EXPORT ShapeCastSettings* ShapeCastSettings_Create() { return new ShapeCastSettings(); }
SHIM_EXPORT void ShapeCastSettings_Destroy(ShapeCastSettings* self) { delete self; }
SHIM_EXPORT void ShapeCastSettings_SetBackFaceMode(ShapeCastSettings* self, uint8 mode) { self->SetBackFaceMode(EBackFaceMode(mode)); }

// ---- Contact events (Brutal.Jolt Manual/ContactEventListener.cs) -----------------------------------------------
// Records contacts from Jolt's worker threads into a fixed buffer, drained between updates.

namespace
{
    struct ContactEvent
    {
        uint32 kind, body1, body2, subShape1, subShape2;
        float penetrationDepth;
        F3 normal, point;
        uint64 userData1, userData2;
    };
    static_assert(sizeof(ContactEvent) == 64 && offsetof(ContactEvent, normal) == 24 && offsetof(ContactEvent, point) == 36 && offsetof(ContactEvent, userData1) == 48, "ContactEvent layout");

    struct ContactEventListener final : ContactListener
    {
        std::vector<ContactEvent> events;
        std::atomic<uint32> count { 0 };
        std::atomic<uint32> dropped { 0 };
        uint32 mask;
        ContactEventListener(uint32 capacity, uint32 inMask) : events(capacity), mask(inMask) { }

        void Record(const ContactEvent& event)
        {
            if ((mask & (1u << event.kind)) == 0)
                return;
            // Claim a slot without a lock: callbacks arrive concurrently, drains only happen between updates.
            const uint32 slot = count.fetch_add(1, std::memory_order_relaxed);
            if (slot < events.size())
                events[slot] = event;
            else
            {
                count.fetch_sub(1, std::memory_order_relaxed);
                dropped.fetch_add(1, std::memory_order_relaxed);
            }
        }
        void Touch(uint32 kind, const Body& body1, const Body& body2, const ContactManifold& manifold)
        {
            ContactEvent event {};
            event.kind = kind;
            event.body1 = Id(body1.GetID());
            event.body2 = Id(body2.GetID());
            event.subShape1 = manifold.mSubShapeID1.GetValue();
            event.subShape2 = manifold.mSubShapeID2.GetValue();
            event.penetrationDepth = manifold.mPenetrationDepth;
            event.normal = F(manifold.mWorldSpaceNormal);
            event.point = F(Vec3(manifold.GetWorldSpaceContactPointOn1(0)));
            event.userData1 = body1.GetUserData();
            event.userData2 = body2.GetUserData();
            Record(event);
        }
        void OnContactAdded(const Body& body1, const Body& body2, const ContactManifold& manifold, ContactSettings&) override { Touch(0, body1, body2, manifold); }
        void OnContactPersisted(const Body& body1, const Body& body2, const ContactManifold& manifold, ContactSettings&) override { Touch(1, body1, body2, manifold); }
        void OnContactRemoved(const SubShapeIDPair& pair) override
        {
            ContactEvent event {};
            event.kind = 2;
            event.body1 = Id(pair.GetBody1ID());
            event.body2 = Id(pair.GetBody2ID());
            event.subShape1 = pair.GetSubShapeID1().GetValue();
            event.subShape2 = pair.GetSubShapeID2().GetValue();
            Record(event);
        }
        uint32 Pending() const { uint32 n = count.load(std::memory_order_acquire); return n < events.size() ? n : uint32(events.size()); }
    };
}
SHIM_EXPORT ContactEventListener* Jolt_ContactEventListenerCreate(uint32 capacity, uint32 mask) { return new ContactEventListener(capacity, mask); }
SHIM_EXPORT void Jolt_ContactEventListenerDestroy(ContactEventListener* listener) { delete listener; }
SHIM_EXPORT ContactListener* Jolt_ContactEventListenerGetBase(ContactEventListener* listener) { return listener; }
SHIM_EXPORT uint32 Jolt_ContactEventListenerDrain(ContactEventListener* listener, ContactEvent* events, uint32 capacity, uint32* remaining)
{
    const uint32 pending = listener->Pending();
    const uint32 copied = pending < capacity ? pending : capacity;
    if (copied > 0)
        std::memcpy(events, listener->events.data(), copied * sizeof(ContactEvent));
    // Oldest first: what did not fit moves to the front for the next drain.
    if (copied < pending)
        std::memmove(listener->events.data(), listener->events.data() + copied, (pending - copied) * sizeof(ContactEvent));
    listener->count.store(pending - copied, std::memory_order_release);
    if (remaining != nullptr)
        *remaining = pending - copied;
    return copied;
}
SHIM_EXPORT void Jolt_ContactEventListenerClear(ContactEventListener* listener) { listener->count.store(0, std::memory_order_release); }
SHIM_EXPORT uint32 Jolt_ContactEventListenerGetPending(ContactEventListener* listener) { return listener->Pending(); }
SHIM_EXPORT uint32 Jolt_ContactEventListenerGetDropped(ContactEventListener* listener) { return listener->dropped.load(std::memory_order_relaxed); }
SHIM_EXPORT uint32 Jolt_ContactEventListenerGetCapacity(ContactEventListener* listener) { return uint32(listener->events.size()); }

// ---- Characters -----------------------------------------------------------------------------------------------

SHIM_EXPORT CharacterVirtualSettings* CharacterVirtualSettings_Create() { return Owned(new CharacterVirtualSettings()); }
SHIM_EXPORT void CharacterVirtualSettings_SetMass(CharacterVirtualSettings* self, float value) { self->mMass = value; }
SHIM_EXPORT void CharacterVirtualSettings_SetMaxStrength(CharacterVirtualSettings* self, float value) { self->mMaxStrength = value; }
SHIM_EXPORT void CharacterBaseSettings_Release(CharacterBaseSettings* self) { self->Release(); }
SHIM_EXPORT void CharacterBaseSettings_SetShape(CharacterBaseSettings* self, Shape* value) { self->mShape = value; }
SHIM_EXPORT void CharacterBaseSettings_SetMaxSlopeAngle(CharacterBaseSettings* self, float value) { self->mMaxSlopeAngle = value; }
SHIM_EXPORT void CharacterBaseSettings_SetEnhancedInternalEdgeRemoval(CharacterBaseSettings* self, Bool8 value) { self->mEnhancedInternalEdgeRemoval = value != 0; }

SHIM_EXPORT void CharacterBase_Release(CharacterBase* self) { self->Release(); }
SHIM_EXPORT float CharacterBase_GetCosMaxSlopeAngle(CharacterBase* self) { return self->GetCosMaxSlopeAngle(); }
SHIM_EXPORT uint32 CharacterBase_GetGroundBodyID(CharacterBase* self) { return Id(self->GetGroundBodyID()); }
SHIM_EXPORT F3 CharacterBase_GetGroundNormal(CharacterBase* self) { return F(self->GetGroundNormal()); }
SHIM_EXPORT F3 CharacterBase_GetGroundPosition(CharacterBase* self) { return F(Vec3(self->GetGroundPosition())); }
SHIM_EXPORT int CharacterBase_GetGroundState(CharacterBase* self) { return int(self->GetGroundState()); }
SHIM_EXPORT uint32 CharacterBase_GetGroundSubShapeID(CharacterBase* self) { return self->GetGroundSubShapeID().GetValue(); }
SHIM_EXPORT F3 CharacterBase_GetGroundVelocity(CharacterBase* self) { return F(self->GetGroundVelocity()); }
SHIM_EXPORT F3 CharacterBase_GetUp(CharacterBase* self) { return F(self->GetUp()); }
SHIM_EXPORT Bool8 CharacterBase_IsSupported(CharacterBase* self) { return self->IsSupported(); }

SHIM_EXPORT CharacterVirtual* CharacterVirtual_Create_2(CharacterVirtualSettings* settings, F3 position, FQ rotation, PhysicsSystem* system)
{
    return Owned(new CharacterVirtual(settings, R(position), Q(rotation), system));
}
SHIM_EXPORT F3 CharacterVirtual_GetPosition(CharacterVirtual* self) { return F(Vec3(self->GetPosition())); }
SHIM_EXPORT void CharacterVirtual_SetPosition(CharacterVirtual* self, F3 position) { self->SetPosition(R(position)); }
SHIM_EXPORT F3 CharacterVirtual_GetLinearVelocity(CharacterVirtual* self) { return F(self->GetLinearVelocity()); }
SHIM_EXPORT void CharacterVirtual_SetLinearVelocity(CharacterVirtual* self, F3 velocity) { self->SetLinearVelocity(V(velocity)); }
SHIM_EXPORT void CharacterVirtual_SetListener(CharacterVirtual* self, CharacterContactListener* listener) { self->SetListener(listener); }
SHIM_EXPORT void CharacterVirtual_SetCharacterVsCharacterCollision(CharacterVirtual* self, CharacterVsCharacterCollision* collision) { self->SetCharacterVsCharacterCollision(collision); }
SHIM_EXPORT void CharacterVirtual_ExtendedUpdate(CharacterVirtual* self, float deltaTime, F3 gravity, const CharacterVirtual::ExtendedUpdateSettings* settings,
    BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter, BodyFilter* bodyFilter, ShapeFilter* shapeFilter, TempAllocator* allocator)
{
    self->ExtendedUpdate(deltaTime, V(gravity), *settings, Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter), *allocator);
}
SHIM_EXPORT void CharacterVirtual_RefreshContacts(CharacterVirtual* self, BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter, BodyFilter* bodyFilter, ShapeFilter* shapeFilter, TempAllocator* allocator)
{
    self->RefreshContacts(Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter), *allocator);
}
SHIM_EXPORT Bool8 CharacterVirtual_SetShape(CharacterVirtual* self, Shape* shape, float maxPenetrationDepth, BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter, BodyFilter* bodyFilter, ShapeFilter* shapeFilter, TempAllocator* allocator)
{
    return self->SetShape(shape, maxPenetrationDepth, Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter), *allocator);
}
SHIM_EXPORT Bool8 CharacterVirtual_StickToFloor(CharacterVirtual* self, F3 stepDown, BroadPhaseLayerFilter* broadPhaseLayerFilter, ObjectLayerFilter* objectLayerFilter, BodyFilter* bodyFilter, ShapeFilter* shapeFilter, TempAllocator* allocator)
{
    return self->StickToFloor(V(stepDown), Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter), *allocator);
}
SHIM_EXPORT CharacterVsCharacterCollisionSimple* CharacterVsCharacterCollisionSimple_Create() { return new CharacterVsCharacterCollisionSimple(); }
SHIM_EXPORT void CharacterVsCharacterCollisionSimple_Destroy(CharacterVsCharacterCollisionSimple* self) { delete self; }
SHIM_EXPORT void CharacterVsCharacterCollisionSimple_Add(CharacterVsCharacterCollisionSimple* self, CharacterVirtual* character) { self->Add(character); }
SHIM_EXPORT void CharacterVsCharacterCollisionSimple_Remove(CharacterVsCharacterCollisionSimple* self, CharacterVirtual* character) { self->Remove(character); }

// A CharacterContactListener whose callbacks are managed thunks (ManagedCharacterContactListener).
namespace
{
    using CV = CharacterVirtual*;
    struct CharacterContactListenerProxy final : CharacterContactListener
    {
        intptr_t userData = 0;
        void (*adjustBodyVelocity)(CV, Body*, F3*, F3*, intptr_t) = nullptr;
        Bool8 (*contactValidate)(CV, const CharacterContact*, intptr_t) = nullptr;
        void (*contactAdded)(CV, const CharacterContact*, CharacterContactSettings*, intptr_t) = nullptr;
        void (*contactPersisted)(CV, const CharacterContact*, CharacterContactSettings*, intptr_t) = nullptr;
        void (*contactRemoved)(CV, uint32, uint32, intptr_t) = nullptr;
        Bool8 (*characterContactValidate)(CV, const CharacterContact*, intptr_t) = nullptr;
        void (*characterContactAdded)(CV, const CharacterContact*, CharacterContactSettings*, intptr_t) = nullptr;
        void (*characterContactPersisted)(CV, const CharacterContact*, CharacterContactSettings*, intptr_t) = nullptr;
        void (*characterContactRemoved)(CV, uint32, uint32, intptr_t) = nullptr;
        void (*contactSolve)(CV, uint32, uint32, F3, F3, F3, const PhysicsMaterial*, F3, F3*, intptr_t) = nullptr;
        void (*characterContactSolve)(CV, CV, uint32, F3, F3, F3, const PhysicsMaterial*, F3, F3*, intptr_t) = nullptr;

        static CV C(const CharacterVirtual* character) { return const_cast<CV>(character); }
        // Vec3 is 16 bytes with x, y, z first, so managed code can read and write it as a float3.
        static F3* P(Vec3& v) { return reinterpret_cast<F3*>(&v); }

        void OnAdjustBodyVelocity(const CharacterVirtual* character, const Body& body, Vec3& linear, Vec3& angular) override
        {
            if (adjustBodyVelocity != nullptr) adjustBodyVelocity(C(character), const_cast<Body*>(&body), P(linear), P(angular), userData);
        }
        bool OnContactValidate(const CharacterVirtual* character, const CharacterContact& contact) override
        {
            return contactValidate == nullptr || contactValidate(C(character), &contact, userData) != 0;
        }
        void OnContactAdded(const CharacterVirtual* character, const CharacterContact& contact, CharacterContactSettings& settings) override
        {
            if (contactAdded != nullptr) contactAdded(C(character), &contact, &settings, userData);
        }
        void OnContactPersisted(const CharacterVirtual* character, const CharacterContact& contact, CharacterContactSettings& settings) override
        {
            if (contactPersisted != nullptr) contactPersisted(C(character), &contact, &settings, userData);
        }
        void OnContactRemoved(const CharacterVirtual* character, const BodyID& body, const SubShapeID& subShape) override
        {
            if (contactRemoved != nullptr) contactRemoved(C(character), Id(body), subShape.GetValue(), userData);
        }
        bool OnCharacterContactValidate(const CharacterVirtual* character, const CharacterContact& contact) override
        {
            return characterContactValidate == nullptr || characterContactValidate(C(character), &contact, userData) != 0;
        }
        void OnCharacterContactAdded(const CharacterVirtual* character, const CharacterContact& contact, CharacterContactSettings& settings) override
        {
            if (characterContactAdded != nullptr) characterContactAdded(C(character), &contact, &settings, userData);
        }
        void OnCharacterContactPersisted(const CharacterVirtual* character, const CharacterContact& contact, CharacterContactSettings& settings) override
        {
            if (characterContactPersisted != nullptr) characterContactPersisted(C(character), &contact, &settings, userData);
        }
        void OnCharacterContactRemoved(const CharacterVirtual* character, const CharacterID& other, const SubShapeID& subShape) override
        {
            if (characterContactRemoved != nullptr) characterContactRemoved(C(character), other.GetValue(), subShape.GetValue(), userData);
        }
        void OnContactSolve(const CharacterVirtual* character, const BodyID& body, const SubShapeID& subShape, RVec3Arg position, Vec3Arg normal, Vec3Arg velocity,
            const PhysicsMaterial* material, Vec3Arg characterVelocity, Vec3& newCharacterVelocity) override
        {
            if (contactSolve != nullptr)
                contactSolve(C(character), Id(body), subShape.GetValue(), F(Vec3(position)), F(normal), F(velocity), material, F(characterVelocity), P(newCharacterVelocity), userData);
        }
        void OnCharacterContactSolve(const CharacterVirtual* character, const CharacterVirtual* other, const SubShapeID& subShape, RVec3Arg position, Vec3Arg normal, Vec3Arg velocity,
            const PhysicsMaterial* material, Vec3Arg characterVelocity, Vec3& newCharacterVelocity) override
        {
            if (characterContactSolve != nullptr)
                characterContactSolve(C(character), C(other), subShape.GetValue(), F(Vec3(position)), F(normal), F(velocity), material, F(characterVelocity), P(newCharacterVelocity), userData);
        }
    };
}
SHIM_EXPORT CharacterContactListenerProxy* CharacterContactListener_CreateProxy(intptr_t userData) { auto* proxy = new CharacterContactListenerProxy(); proxy->userData = userData; return proxy; }
SHIM_EXPORT void CharacterContactListener_DestroyProxy(CharacterContactListenerProxy* self) { delete self; }
SHIM_EXPORT CharacterContactListener* CharacterContactListener_ProxyGetBase(CharacterContactListenerProxy* self) { return self; }
#define SHIM_PROXY_SETTER(Name, field) \
    SHIM_EXPORT void CharacterContactListener_ProxySet##Name(CharacterContactListenerProxy* self, decltype(CharacterContactListenerProxy::field) callback) { self->field = callback; }
SHIM_PROXY_SETTER(OnAdjustBodyVelocity, adjustBodyVelocity)
SHIM_PROXY_SETTER(OnContactValidate, contactValidate)
SHIM_PROXY_SETTER(OnContactAdded, contactAdded)
SHIM_PROXY_SETTER(OnContactPersisted, contactPersisted)
SHIM_PROXY_SETTER(OnContactRemoved, contactRemoved)
SHIM_PROXY_SETTER(OnCharacterContactValidate, characterContactValidate)
SHIM_PROXY_SETTER(OnCharacterContactAdded, characterContactAdded)
SHIM_PROXY_SETTER(OnCharacterContactPersisted, characterContactPersisted)
SHIM_PROXY_SETTER(OnCharacterContactRemoved, characterContactRemoved)
SHIM_PROXY_SETTER(OnContactSolve, contactSolve)
SHIM_PROXY_SETTER(OnCharacterContactSolve, characterContactSolve)
#undef SHIM_PROXY_SETTER

// ---- Constraints ----------------------------------------------------------------------------------------------

SHIM_EXPORT void Constraint_Release(Constraint* self) { self->Release(); }
SHIM_EXPORT void ConstraintSettings_Release(ConstraintSettings* self) { self->Release(); }
SHIM_EXPORT SpringSettings* SpringSettings_Create_2(uint8 mode, float frequencyOrStiffness, float damping) { return new SpringSettings(ESpringMode(mode), frequencyOrStiffness, damping); }
SHIM_EXPORT void SpringSettings_Destroy(SpringSettings* self) { delete self; }
SHIM_EXPORT void SpringSettings_SetFrequency(SpringSettings* self, float value) { self->mFrequency = value; }
SHIM_EXPORT void SpringSettings_SetDamping(SpringSettings* self, float value) { self->mDamping = value; }
SHIM_EXPORT SpringSettings* MotorSettings_GetSpringSettings(MotorSettings* self) { return new SpringSettings(self->mSpringSettings); }
SHIM_EXPORT void MotorSettings_SetSpringSettings(MotorSettings* self, SpringSettings* value) { self->mSpringSettings = *value; }

SHIM_EXPORT HingeConstraintSettings* HingeConstraintSettings_Create() { return Owned(new HingeConstraintSettings()); }
SHIM_EXPORT void HingeConstraintSettings_SetPoint1(HingeConstraintSettings* self, F3 value) { self->mPoint1 = R(value); }
SHIM_EXPORT void HingeConstraintSettings_SetPoint2(HingeConstraintSettings* self, F3 value) { self->mPoint2 = R(value); }
SHIM_EXPORT void HingeConstraintSettings_SetHingeAxis1(HingeConstraintSettings* self, F3 value) { self->mHingeAxis1 = V(value); }
SHIM_EXPORT void HingeConstraintSettings_SetHingeAxis2(HingeConstraintSettings* self, F3 value) { self->mHingeAxis2 = V(value); }
SHIM_EXPORT void HingeConstraintSettings_SetNormalAxis1(HingeConstraintSettings* self, F3 value) { self->mNormalAxis1 = V(value); }
SHIM_EXPORT void HingeConstraintSettings_SetNormalAxis2(HingeConstraintSettings* self, F3 value) { self->mNormalAxis2 = V(value); }
SHIM_EXPORT void HingeConstraintSettings_SetLimitsMin(HingeConstraintSettings* self, float value) { self->mLimitsMin = value; }
SHIM_EXPORT void HingeConstraintSettings_SetLimitsMax(HingeConstraintSettings* self, float value) { self->mLimitsMax = value; }
SHIM_EXPORT HingeConstraint* HingeConstraint_Create(Body* body1, Body* body2, HingeConstraintSettings* settings) { return Owned(new HingeConstraint(*body1, *body2, *settings)); }
SHIM_EXPORT MotorSettings* HingeConstraint_GetMotorSettings(HingeConstraint* self) { return &self->GetMotorSettings(); }
SHIM_EXPORT void HingeConstraint_SetMotorState(HingeConstraint* self, int state) { self->SetMotorState(EMotorState(state)); }
SHIM_EXPORT void HingeConstraint_SetTargetAngle(HingeConstraint* self, float angle) { self->SetTargetAngle(angle); }

// ---- Vehicles -------------------------------------------------------------------------------------------------

SHIM_EXPORT LinearCurve* LinearCurve_Create() { return new LinearCurve(); }
SHIM_EXPORT void LinearCurve_Destroy(LinearCurve* self) { delete self; }
SHIM_EXPORT void LinearCurve_AddPoint(LinearCurve* self, float x, float y) { self->AddPoint(x, y); }

SHIM_EXPORT WheelSettingsWV* WheelSettingsWV_Create() { return Owned(new WheelSettingsWV()); }
SHIM_EXPORT void WheelSettings_Release(WheelSettings* self) { self->Release(); }
SHIM_EXPORT void WheelSettings_SetPosition(WheelSettings* self, F3 value) { self->mPosition = V(value); }
SHIM_EXPORT void WheelSettings_SetSuspensionDirection(WheelSettings* self, F3 value) { self->mSuspensionDirection = V(value); }
SHIM_EXPORT void WheelSettings_SetSteeringAxis(WheelSettings* self, F3 value) { self->mSteeringAxis = V(value); }
SHIM_EXPORT void WheelSettings_SetWheelUp(WheelSettings* self, F3 value) { self->mWheelUp = V(value); }
SHIM_EXPORT void WheelSettings_SetWheelForward(WheelSettings* self, F3 value) { self->mWheelForward = V(value); }
SHIM_EXPORT void WheelSettings_SetSuspensionMinLength(WheelSettings* self, float value) { self->mSuspensionMinLength = value; }
SHIM_EXPORT void WheelSettings_SetSuspensionMaxLength(WheelSettings* self, float value) { self->mSuspensionMaxLength = value; }
SHIM_EXPORT void WheelSettings_SetSuspensionSpring(WheelSettings* self, SpringSettings* value) { self->mSuspensionSpring = *value; }
SHIM_EXPORT void WheelSettings_SetRadius(WheelSettings* self, float value) { self->mRadius = value; }
SHIM_EXPORT void WheelSettings_SetWidth(WheelSettings* self, float value) { self->mWidth = value; }
SHIM_EXPORT void WheelSettingsWV_SetLateralFriction(WheelSettingsWV* self, LinearCurve* value) { self->mLateralFriction = *value; }
SHIM_EXPORT void WheelSettingsWV_SetLongitudinalFriction(WheelSettingsWV* self, LinearCurve* value) { self->mLongitudinalFriction = *value; }
SHIM_EXPORT void WheelSettingsWV_SetMaxBrakeTorque(WheelSettingsWV* self, float value) { self->mMaxBrakeTorque = value; }
SHIM_EXPORT void WheelSettingsWV_SetMaxHandBrakeTorque(WheelSettingsWV* self, float value) { self->mMaxHandBrakeTorque = value; }
SHIM_EXPORT void WheelSettingsWV_SetMaxSteerAngle(WheelSettingsWV* self, float value) { self->mMaxSteerAngle = value; }

SHIM_EXPORT void VehicleEngineSettings_Destroy(VehicleEngineSettings* self) { delete self; }
SHIM_EXPORT void VehicleEngineSettings_SetMaxTorque(VehicleEngineSettings* self, float value) { self->mMaxTorque = value; }
SHIM_EXPORT void VehicleEngineSettings_SetMaxRPM(VehicleEngineSettings* self, float value) { self->mMaxRPM = value; }
SHIM_EXPORT void VehicleTransmissionSettings_Destroy(VehicleTransmissionSettings* self) { delete self; }
SHIM_EXPORT void VehicleTransmissionSettings_SetMode(VehicleTransmissionSettings* self, uint8 value) { self->mMode = ETransmissionMode(value); }
SHIM_EXPORT void VehicleTransmissionSettings_SetGearRatios(VehicleTransmissionSettings* self, const float* value, size_t count) { self->mGearRatios.assign(value, value + count); }
SHIM_EXPORT void VehicleTransmissionSettings_SetShiftUpRPM(VehicleTransmissionSettings* self, float value) { self->mShiftUpRPM = value; }
SHIM_EXPORT void VehicleTransmissionSettings_SetShiftDownRPM(VehicleTransmissionSettings* self, float value) { self->mShiftDownRPM = value; }

namespace
{
    struct ManagedDifferential { int leftWheel, rightWheel; float differentialRatio, leftRightSplit, limitedSlipRatio, engineTorqueRatio; };
    static_assert(sizeof(ManagedDifferential) == 24, "VehicleDifferentialSettings layout");
}
SHIM_EXPORT WheeledVehicleControllerSettings* WheeledVehicleControllerSettings_Create() { return Owned(new WheeledVehicleControllerSettings()); }
SHIM_EXPORT void VehicleControllerSettings_Release(VehicleControllerSettings* self) { self->Release(); }
SHIM_EXPORT VehicleEngineSettings* WheeledVehicleControllerSettings_GetEngine(WheeledVehicleControllerSettings* self) { return new VehicleEngineSettings(self->mEngine); }
SHIM_EXPORT void WheeledVehicleControllerSettings_SetEngine(WheeledVehicleControllerSettings* self, VehicleEngineSettings* value) { self->mEngine = *value; }
SHIM_EXPORT VehicleTransmissionSettings* WheeledVehicleControllerSettings_GetTransmission(WheeledVehicleControllerSettings* self) { return new VehicleTransmissionSettings(self->mTransmission); }
SHIM_EXPORT void WheeledVehicleControllerSettings_SetTransmission(WheeledVehicleControllerSettings* self, VehicleTransmissionSettings* value) { self->mTransmission = *value; }
SHIM_EXPORT void WheeledVehicleControllerSettings_SetDifferentials(WheeledVehicleControllerSettings* self, const ManagedDifferential* value, size_t count)
{
    self->mDifferentials.clear();
    for (size_t i = 0; i < count; ++i)
    {
        VehicleDifferentialSettings differential;
        differential.mLeftWheel = value[i].leftWheel;
        differential.mRightWheel = value[i].rightWheel;
        differential.mDifferentialRatio = value[i].differentialRatio;
        differential.mLeftRightSplit = value[i].leftRightSplit;
        differential.mLimitedSlipRatio = value[i].limitedSlipRatio;
        differential.mEngineTorqueRatio = value[i].engineTorqueRatio;
        self->mDifferentials.push_back(differential);
    }
}

SHIM_EXPORT VehicleConstraintSettings* VehicleConstraintSettings_Create() { return Owned(new VehicleConstraintSettings()); }
SHIM_EXPORT void VehicleConstraintSettings_SetUp(VehicleConstraintSettings* self, F3 value) { self->mUp = V(value); }
SHIM_EXPORT void VehicleConstraintSettings_SetForward(VehicleConstraintSettings* self, F3 value) { self->mForward = V(value); }
SHIM_EXPORT void VehicleConstraintSettings_SetMaxPitchRollAngle(VehicleConstraintSettings* self, float value) { self->mMaxPitchRollAngle = value; }
SHIM_EXPORT void VehicleConstraintSettings_SetController(VehicleConstraintSettings* self, VehicleControllerSettings* value) { self->mController = value; }
SHIM_EXPORT void VehicleConstraintSettings_SetWheels(VehicleConstraintSettings* self, WheelSettings* const* value, size_t count)
{
    self->mWheels.clear();
    for (size_t i = 0; i < count; ++i)
        self->mWheels.push_back(value[i]);
}
SHIM_EXPORT VehicleConstraint* VehicleConstraint_Create(Body* vehicleBody, VehicleConstraintSettings* settings) { return Owned(new VehicleConstraint(*vehicleBody, *settings)); }
SHIM_EXPORT PhysicsStepListener* VehicleConstraint_AsPhysicsStepListener(VehicleConstraint* self) { return static_cast<PhysicsStepListener*>(self); }
SHIM_EXPORT VehicleController* VehicleConstraint_GetController(VehicleConstraint* self) { return self->GetController(); }
SHIM_EXPORT Wheel* VehicleConstraint_GetWheel(VehicleConstraint* self, uint32 index, uint32* inRange)
{
    const bool valid = index < self->GetWheels().size();
    *inRange = valid ? 1 : 0;
    return valid ? self->GetWheel(index) : nullptr;
}
SHIM_EXPORT void VehicleConstraint_SetVehicleCollisionTester(VehicleConstraint* self, VehicleCollisionTester* tester) { self->SetVehicleCollisionTester(tester); }
SHIM_EXPORT VehicleCollisionTesterCastCylinder* VehicleCollisionTesterCastCylinder_Create(uint16 objectLayer, float convexRadiusFraction) { return Owned(new VehicleCollisionTesterCastCylinder(objectLayer, convexRadiusFraction)); }
SHIM_EXPORT void VehicleCollisionTester_Release(VehicleCollisionTester* self) { self->Release(); }
SHIM_EXPORT VehicleEngine* WheeledVehicleController_GetEngine(WheeledVehicleController* self) { return &self->GetEngine(); }
SHIM_EXPORT VehicleTransmission* WheeledVehicleController_GetTransmission(WheeledVehicleController* self) { return &self->GetTransmission(); }
SHIM_EXPORT void WheeledVehicleController_SetDriverInput(WheeledVehicleController* self, float forward, float right, float brake, float handBrake) { self->SetDriverInput(forward, right, brake, handBrake); }
SHIM_EXPORT float VehicleEngine_GetCurrentRPM(VehicleEngine* self) { return self->GetCurrentRPM(); }
SHIM_EXPORT int VehicleTransmission_GetCurrentGear(VehicleTransmission* self) { return self->GetCurrentGear(); }
SHIM_EXPORT void VehicleTransmission_Set(VehicleTransmission* self, int currentGear, float clutchFriction) { self->Set(currentGear, clutchFriction); }
SHIM_EXPORT float Wheel_GetRotationAngle(Wheel* self) { return self->GetRotationAngle(); }
SHIM_EXPORT float Wheel_GetSteerAngle(Wheel* self) { return self->GetSteerAngle(); }
SHIM_EXPORT float Wheel_GetSuspensionLength(Wheel* self) { return self->GetSuspensionLength(); }
SHIM_EXPORT Bool8 Wheel_HasContact(Wheel* self) { return self->HasContact(); }
