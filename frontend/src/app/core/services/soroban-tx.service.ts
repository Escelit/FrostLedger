import { Injectable, inject } from '@angular/core';
import {
  Contract,
  TransactionBuilder,
  Address,
  nativeToScVal,
  xdr,
  rpc,
} from '@stellar/stellar-sdk';
import { environment } from '../../../environments/environment';
import { WalletService } from './wallet.service';

export interface SorobanTxResult {
  hash: string;
  status: string;
}

/**
 * Client-side Soroban XDR builder, simulator, signer (via Varial/Freighter/MetaMask),
 * and RPC submitter using @stellar/stellar-sdk.
 */
@Injectable({ providedIn: 'root' })
export class SorobanTxService {
  private readonly wallet = inject(WalletService);
  private readonly server = new rpc.Server(environment.sorobanRpcUrl);

  async buildAndSignContractCall(
    contractId: string,
    method: string,
    args: xdr.ScVal[],
  ): Promise<SorobanTxResult> {
    const publicKey = this.wallet.publicKey();
    if (!publicKey) {
      throw new Error('Connect a Stellar wallet before signing transactions.');
    }
    if (!contractId) {
      throw new Error('Contract ID is not configured in environment.');
    }

    const account = await this.server.getAccount(publicKey);
    const contract = new Contract(contractId);

    const tx = new TransactionBuilder(account, {
      fee: '100000',
      networkPassphrase: environment.networkPassphrase,
    })
      .addOperation(contract.call(method, ...args))
      .setTimeout(60)
      .build();

    const prepared = await this.server.prepareTransaction(tx);
    const signedXdr = await this.wallet.signTransaction(prepared.toXDR());
    const signedTx = TransactionBuilder.fromXDR(
      signedXdr,
      environment.networkPassphrase,
    );

    const response = await this.server.sendTransaction(signedTx);
    return {
      hash: response.hash,
      status: response.status,
    };
  }

  async createShipmentOnChain(
    shipmentIdBytes: Uint8Array,
    productHashBytes: Uint8Array,
    tempMinDeci: number,
    tempMaxDeci: number,
    humidityMaxDeci: number,
  ): Promise<SorobanTxResult> {
    const pk = this.wallet.publicKey();
    if (!pk) throw new Error('Wallet not connected');

    return this.buildAndSignContractCall(
      environment.contracts.shipmentRegistry,
      'create_shipment',
      [
        nativeToScVal(shipmentIdBytes, { type: 'bytes' }),
        new Address(pk).toScVal(),
        nativeToScVal(productHashBytes, { type: 'bytes' }),
        nativeToScVal(tempMinDeci, { type: 'i32' }),
        nativeToScVal(tempMaxDeci, { type: 'i32' }),
        nativeToScVal(humidityMaxDeci, { type: 'u32' }),
      ],
    );
  }

  async acceptHandoffOnChain(handoffIdBytes: Uint8Array): Promise<SorobanTxResult> {
    return this.buildAndSignContractCall(
      environment.contracts.custodyLedger,
      'accept_handoff',
      [nativeToScVal(handoffIdBytes, { type: 'bytes' })],
    );
  }

  async createPolicyOnChain(
    policyIdBytes: Uint8Array,
    shipmentIdBytes: Uint8Array,
    beneficiary: string,
    assetContractId: string,
    premiumStroops: bigint,
    payoutStroops: bigint,
    minBreachDurationSeconds: number,
  ): Promise<SorobanTxResult> {
    const pk = this.wallet.publicKey();
    if (!pk) throw new Error('Wallet not connected');

    const params = nativeToScVal(
      {
        policy_id: policyIdBytes,
        shipment_id: shipmentIdBytes,
        insurer: new Address(pk),
        beneficiary: new Address(beneficiary),
        asset: new Address(assetContractId),
        premium_stroops: premiumStroops,
        payout_stroops: payoutStroops,
        min_breach_duration_seconds: minBreachDurationSeconds,
        destination_chain: null,
        destination_address: null,
      },
      {
        type: {
          policy_id: ['bytes'],
          shipment_id: ['bytes'],
          insurer: ['address'],
          beneficiary: ['address'],
          asset: ['address'],
          premium_stroops: ['i128'],
          payout_stroops: ['i128'],
          min_breach_duration_seconds: ['u32'],
          destination_chain: ['option', 'symbol'],
          destination_address: ['option', 'bytes'],
        } as unknown as string,
      },
    );

    return this.buildAndSignContractCall(
      environment.contracts.insuranceVault,
      'create_policy_with_asset',
      [params],
    );
  }

  async triggerPayoutOnChain(
    policyIdBytes: Uint8Array,
    breachIdBytes: Uint8Array,
  ): Promise<SorobanTxResult> {
    return this.buildAndSignContractCall(
      environment.contracts.insuranceVault,
      'trigger_payout',
      [
        nativeToScVal(policyIdBytes, { type: 'bytes' }),
        nativeToScVal(breachIdBytes, { type: 'bytes' }),
      ],
    );
  }
}
