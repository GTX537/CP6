<template>
  <WarehouseMasterOwnerView kind="locations">
    <template #warehouse-tools="{ warehouseId }">
      <SpaceTargetCatalogue :key="warehouseId" :warehouse-id="warehouseId" />
      <SpaceAdoption :warehouse-id="warehouseId" />
    </template>
  </WarehouseMasterOwnerView>
</template>
<script setup lang="ts">
import SpaceTargetCatalogue from './SpaceTargetCatalogue.vue'
import SpaceAdoption from './SpaceAdoption.vue'
import WarehouseMasterOwnerView from './WarehouseMasterOwnerView.vue'
</script>
